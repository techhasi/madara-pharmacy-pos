using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using Madara.Shared;
using Newtonsoft.Json;

namespace Madara.Service.Handlers
{
    public static class BillHandler
    {
        // ── POST /api/v1/bills ───────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("cashier","owner");
            var req  = rc.Body<CreateBillRequest>();
            if (req == null) throw new HttpException(400, "body required");
            if (req.Payments == null || req.Payments.Count == 0) throw new HttpException(400, "payments required");

            using (var conn = Db.Open())
            {
                BillResponse result = null;
                bool conflict = false;

                Db.WithImmediate(conn, tx =>
                {
                    // load slip
                    string slipStatus;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT status FROM slips WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", req.SlipId));
                        var v = cmd.ExecuteScalar();
                        if (v == null) throw new HttpException(404, "slip not found");
                        slipStatus = (string)v;
                    }
                    if (slipStatus != "open") { conflict = true; return; }

                    // load slip lines
                    var lines = new List<(int LineId, int ItemId, int BatchId, int Qty, long UnitPrice)>();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT id,item_id,batch_id,qty,unit_price_cents FROM slip_lines WHERE slip_id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", req.SlipId));
                        using (var r = cmd.ExecuteReader())
                            while (r.Read())
                                lines.Add((r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt64(4)));
                    }

                    // check schedule3 items need a prescription
                    if ("1" == Db.GetSetting(conn, "require_rx_for_schedule3", "1"))
                    {
                        string prescId;
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "SELECT prescription_id FROM slips WHERE id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@id", req.SlipId));
                            var pv = cmd.ExecuteScalar();
                            prescId = pv == null || pv == DBNull.Value ? null : pv.ToString();
                        }
                        if (prescId == null)
                        {
                            foreach (var l in lines)
                            {
                                using (var cmd = conn.CreateCommand())
                                {
                                    cmd.Transaction = tx;
                                    cmd.CommandText = "SELECT is_schedule3 FROM items WHERE id=@id";
                                    cmd.Parameters.Add(new SQLiteParameter("@id", l.ItemId));
                                    var v = cmd.ExecuteScalar();
                                    if (v != null && v != DBNull.Value && Convert.ToBoolean(v))
                                        throw new HttpException(422, "prescription required for schedule III items");
                                }
                            }
                        }
                    }

                    // re-validate reservations and stock
                    foreach (var l in lines)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = @"SELECT b.remaining_qty FROM batches b WHERE b.id=@bid";
                            cmd.Parameters.Add(new SQLiteParameter("@bid", l.BatchId));
                            var v = cmd.ExecuteScalar();
                            if (v == null || Convert.ToInt32(v) < l.Qty) { conflict = true; return; }
                        }
                    }

                    // compute gross and net
                    long grossCents = 0;
                    foreach (var l in lines) grossCents += l.UnitPrice * l.Qty;

                    long discountCents = 0;
                    if (!string.IsNullOrEmpty(req.DiscountType))
                    {
                        if (req.DiscountType == "percent")
                            discountCents = grossCents * req.DiscountValue / 10000; // basis points
                        else
                            discountCents = req.DiscountValue;
                    }
                    long netCents = grossCents - discountCents;

                    long paidCents = 0;
                    foreach (var p in req.Payments) paidCents += p.AmountCents;
                    if (paidCents < netCents) throw new HttpException(422, "payment insufficient");

                    bool cashOnly = req.Payments.TrueForAll(p => p.Method == "cash");
                    long changeCents = cashOnly ? Math.Max(0, paidCents - netCents) : 0;

                    // find open shift for this cashier
                    int? shiftId = null;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL LIMIT 1";
                        cmd.Parameters.Add(new SQLiteParameter("@u", info.UserId));
                        var v = cmd.ExecuteScalar();
                        if (v != null && v != DBNull.Value) shiftId = Convert.ToInt32(v);
                    }

                    // map discount_type to schema enum ('none','pct','amount','loyalty')
                    string discTypeDb = req.DiscountType == "percent" ? "pct"
                                      : req.DiscountType == "fixed"   ? "amount"
                                      : "none";
                    // map bill type to schema enum
                    string billTypeDb = req.Type == "wholesale" ? "wholesale" : "normal";

                    // insert bill (bill_no is NOT NULL; use temp then update)
                    long billId;
                    string billNo;
                    string tmpBillNo = "BL_T_" + Math.Abs(new Random().Next());
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"INSERT INTO bills(bill_no,slip_id,cashier_id,shift_id,type,status,
                                            gross_cents,discount_type,discount_value,discount_reason,
                                            net_cents,paid_cents,change_cents,paid_at)
                                            VALUES(@bn,@sl,@ca,@sh,@ty,'paid',@gr,@dt,@dv,@dr,@ne,@pa,@ch,datetime('now'));
                                            SELECT last_insert_rowid();";
                        cmd.Parameters.Add(new SQLiteParameter("@bn", tmpBillNo));
                        cmd.Parameters.Add(new SQLiteParameter("@sl", req.SlipId));
                        cmd.Parameters.Add(new SQLiteParameter("@ca", info.UserId));
                        cmd.Parameters.Add(new SQLiteParameter("@sh", (object)shiftId ?? DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@ty", billTypeDb));
                        cmd.Parameters.Add(new SQLiteParameter("@gr", grossCents));
                        cmd.Parameters.Add(new SQLiteParameter("@dt", discTypeDb));
                        cmd.Parameters.Add(new SQLiteParameter("@dv", req.DiscountValue));
                        cmd.Parameters.Add(new SQLiteParameter("@dr", (object)req.DiscountReason ?? DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@ne", netCents));
                        cmd.Parameters.Add(new SQLiteParameter("@pa", paidCents));
                        cmd.Parameters.Add(new SQLiteParameter("@ch", changeCents));
                        billId = (long)cmd.ExecuteScalar();
                    }
                    billNo = $"BL{billId:D6}";
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE bills SET bill_no=@bn WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@bn", billNo));
                        cmd.Parameters.Add(new SQLiteParameter("@id", billId));
                        cmd.ExecuteNonQuery();
                    }

                    // bill lines + decrement stock
                    foreach (var l in lines)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = @"INSERT INTO bill_lines(bill_id,item_id,batch_id,qty,unit_price_cents,line_total_cents)
                                                VALUES(@b,@i,@ba,@q,@u,@t)";
                            cmd.Parameters.Add(new SQLiteParameter("@b",  billId));
                            cmd.Parameters.Add(new SQLiteParameter("@i",  l.ItemId));
                            cmd.Parameters.Add(new SQLiteParameter("@ba", l.BatchId));
                            cmd.Parameters.Add(new SQLiteParameter("@q",  l.Qty));
                            cmd.Parameters.Add(new SQLiteParameter("@u",  l.UnitPrice));
                            cmd.Parameters.Add(new SQLiteParameter("@t",  l.UnitPrice * l.Qty));
                            cmd.ExecuteNonQuery();
                        }
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "UPDATE batches SET remaining_qty=remaining_qty-@q WHERE id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@q",  l.Qty));
                            cmd.Parameters.Add(new SQLiteParameter("@id", l.BatchId));
                            cmd.ExecuteNonQuery();
                        }
                    }

                    // payments
                    foreach (var p in req.Payments)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = @"INSERT INTO bill_payments(bill_id,method,amount_cents,reference,card_last4)
                                                VALUES(@b,@m,@a,@r,@c)";
                            cmd.Parameters.Add(new SQLiteParameter("@b", billId));
                            cmd.Parameters.Add(new SQLiteParameter("@m", p.Method));
                            cmd.Parameters.Add(new SQLiteParameter("@a", p.AmountCents));
                            cmd.Parameters.Add(new SQLiteParameter("@r", (object)p.Reference ?? DBNull.Value));
                            cmd.Parameters.Add(new SQLiteParameter("@c", (object)p.CardLast4 ?? DBNull.Value));
                            cmd.ExecuteNonQuery();
                        }
                    }

                    // release reservations + mark slip paid
                    SlipHandler.ReleaseReservations(conn, tx, req.SlipId);
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE slips SET status='paid' WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", req.SlipId));
                        cmd.ExecuteNonQuery();
                    }

                    // audit
                    AuthHandler.AuditLog(conn, info.UserId, "bill_create", null, $"{{\"bill_id\":{billId}}}");

                    string paidAt;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT paid_at FROM bills WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", billId));
                        paidAt = (string)cmd.ExecuteScalar();
                    }

                    result = new BillResponse { Id=(int)billId, BillNo=billNo, Status="paid",
                        GrossCents=grossCents, NetCents=netCents, ChangeCents=changeCents, PaidAt=paidAt };
                });

                if (conflict) throw new HttpException(409, "slip not open or stock race");
                return result;
            }
        }

        // ── POST /api/v1/bills/{id}/dispense ─────────────────────────────────
        public static object Dispense(RequestContext rc)
        {
            var info = rc.Auth("pharmacist","owner");
            int id   = rc.RouteId();

            using (var conn = Db.Open())
            {
                bool conflict = false;
                DispenseResponse result = null;

                Db.WithImmediate(conn, tx =>
                {
                    string status;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT status FROM bills WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        var v = cmd.ExecuteScalar();
                        if (v == null) throw new HttpException(404, "bill not found");
                        status = (string)v;
                    }
                    if (status != "paid") { conflict = true; return; }

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE bills SET status='dispensed',dispensed_at=datetime('now'),pharmacist_id=@p WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@p",  info.UserId));
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        cmd.ExecuteNonQuery();
                    }

                    AuthHandler.AuditLog(conn, info.UserId, "bill_dispense", null, $"{{\"bill_id\":{id}}}");

                    string dispensedAt;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT dispensed_at FROM bills WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        dispensedAt = (string)cmd.ExecuteScalar();
                    }
                    result = new DispenseResponse { Id=id, Status="dispensed", DispensedAt=dispensedAt, PharmacistId=info.UserId };
                });

                if (conflict) throw new HttpException(409, "bill not in paid state");
                return result;
            }
        }

        // ── POST /api/v1/bills/{id}/cancel ───────────────────────────────────
        public static object Cancel(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id   = rc.RouteId();
            var req  = rc.Body<BillCancelRequest>();
            if (req == null || string.IsNullOrWhiteSpace(req.Reason)) throw new HttpException(400, "reason required");

            using (var conn = Db.Open())
            {
                object result = null;
                Db.WithImmediate(conn, tx =>
                {
                    string status; string paidAt;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT status, paid_at FROM bills WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        using (var r = cmd.ExecuteReader())
                        {
                            if (!r.Read()) throw new HttpException(404, "bill not found");
                            status = r.GetString(0);
                            paidAt = r.IsDBNull(1) ? null : r.GetString(1);
                        }
                    }
                    if (paidAt != null)
                    {
                        var paid = DateTime.Parse(paidAt);
                        if (DateTime.UtcNow - paid > TimeSpan.FromHours(24))
                            throw new HttpException(422, "cancel window elapsed", "cancel_window_elapsed");
                    }

                    // create credit note (cn_no is NOT NULL UNIQUE; use temp then update)
                    long cnId; string cnNo;
                    long billTotal;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"SELECT COALESCE(net_cents,0) FROM bills WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        billTotal = Convert.ToInt64(cmd.ExecuteScalar());
                    }
                    string tmpCnNo = "CN_T_" + Math.Abs(new Random().Next());
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"INSERT INTO credit_notes(cn_no,original_bill_id,reason,total_cents,status,issued_by)
                                            VALUES(@cn,@b,@r,@t,'open',@u); SELECT last_insert_rowid();";
                        cmd.Parameters.Add(new SQLiteParameter("@cn", tmpCnNo));
                        cmd.Parameters.Add(new SQLiteParameter("@b",  id));
                        cmd.Parameters.Add(new SQLiteParameter("@r",  req.Reason));
                        cmd.Parameters.Add(new SQLiteParameter("@t",  billTotal));
                        cmd.Parameters.Add(new SQLiteParameter("@u",  info.UserId));
                        cnId = (long)cmd.ExecuteScalar();
                    }
                    cnNo = $"CN{cnId:D6}";
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE credit_notes SET cn_no=@cn WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@cn", cnNo));
                        cmd.Parameters.Add(new SQLiteParameter("@id", cnId));
                        cmd.ExecuteNonQuery();
                    }

                    if (req.ReturnToStock)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "SELECT batch_id, qty FROM bill_lines WHERE bill_id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@id", id));
                            var updates = new List<(int, int)>();
                            using (var r = cmd.ExecuteReader())
                                while (r.Read()) updates.Add((r.GetInt32(0), r.GetInt32(1)));
                            foreach (var (batchId, qty) in updates)
                            {
                                using (var upd = conn.CreateCommand())
                                {
                                    upd.Transaction = tx;
                                    upd.CommandText = "UPDATE batches SET remaining_qty=remaining_qty+@q WHERE id=@id";
                                    upd.Parameters.Add(new SQLiteParameter("@q",  qty));
                                    upd.Parameters.Add(new SQLiteParameter("@id", batchId));
                                    upd.ExecuteNonQuery();
                                }
                            }
                        }
                    }

                    string oldJson;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT status FROM bills WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        oldJson = $"{{\"status\":\"{cmd.ExecuteScalar()}\"}}";
                    }

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE bills SET status='cancelled' WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        cmd.ExecuteNonQuery();
                    }

                    AuthHandler.AuditLog(conn, info.UserId, "bill_cancel", oldJson,
                        $"{{\"bill_id\":{id},\"cn_id\":{cnId},\"reason\":\"{req.Reason}\"}}");

                    result = new { bill = new { id, status = "cancelled" },
                        credit_note = new { id = cnId, cn_no = cnNo, total_cents = 0 } };
                });
                return result;
            }
        }

        // ── GET /api/v1/bills/{id} ───────────────────────────────────────────
        public static object Get(RequestContext rc)
        {
            var info = rc.Auth("cashier","pharmacist","owner");
            int id   = rc.RouteId();
            bool showCost = info.Role != "pharmacist";

            using (var conn = Db.Open())
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT id,bill_no,status,gross_cents,net_cents,paid_at,change_cents FROM bills WHERE id=@id";
                    cmd.Parameters.Add(new SQLiteParameter("@id", id));
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read()) throw new HttpException(404, "bill not found");
                        return new { id=r.GetInt32(0), bill_no=r.GetString(1), status=r.GetString(2),
                            gross_cents=r.GetInt64(3), net_cents=r.GetInt64(4),
                            paid_at=r.IsDBNull(5)?null:r.GetString(5), change_cents=r.GetInt64(6) };
                    }
                }
            }
        }
    }
}
