using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class GrnHandler
    {
        // ── POST /api/v1/grns ────────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("preparer","owner");
            var req  = rc.Body<CreateGrnRequest>();
            if (req == null || req.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");

            using (var conn = Db.Open())
            {
                long grnId = 0;
                Db.WithImmediate(conn, tx =>
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"INSERT INTO grns(supplier_id,invoice_no,invoice_date,status,received_by)
                                            VALUES(@s,@i,@d,'pending',@u); SELECT last_insert_rowid();";
                        cmd.Parameters.Add(new SQLiteParameter("@s", req.SupplierId));
                        cmd.Parameters.Add(new SQLiteParameter("@i", (object)req.InvoiceNo ?? DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@d", (object)req.InvoiceDate ?? DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@u", info.UserId));
                        grnId = (long)cmd.ExecuteScalar();
                    }
                    foreach (var l in req.Lines)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = @"INSERT INTO grn_lines(grn_id,item_id,batch_no,expiry_date,
                                                ordered_qty,received_qty,free_qty,unit_cost_cents,
                                                selling_price_cents,wholesale_price_cents)
                                                VALUES(@g,@i,@b,@e,@oq,@rq,@fq,@uc,@sp,@wp)";
                            cmd.Parameters.Add(new SQLiteParameter("@g",  grnId));
                            cmd.Parameters.Add(new SQLiteParameter("@i",  l.ItemId));
                            cmd.Parameters.Add(new SQLiteParameter("@b",  (object)l.BatchNo ?? DBNull.Value));
                            cmd.Parameters.Add(new SQLiteParameter("@e",  (object)l.ExpiryDate ?? DBNull.Value));
                            cmd.Parameters.Add(new SQLiteParameter("@oq", l.OrderedQty));
                            cmd.Parameters.Add(new SQLiteParameter("@rq", l.ReceivedQty));
                            cmd.Parameters.Add(new SQLiteParameter("@fq", l.FreeQty));
                            cmd.Parameters.Add(new SQLiteParameter("@uc", l.UnitCostCents));
                            cmd.Parameters.Add(new SQLiteParameter("@sp", l.SellingPriceCents));
                            cmd.Parameters.Add(new SQLiteParameter("@wp", l.WholesalePriceCents));
                            cmd.ExecuteNonQuery();
                        }
                    }
                });
                return new { id = grnId, status = "pending" };
            }
        }

        // ── POST /api/v1/grns/{id}/confirm ───────────────────────────────────
        public static object Confirm(RequestContext rc)
        {
            var info = rc.Auth("preparer","owner");
            int id   = rc.RouteId();

            using (var conn = Db.Open())
            {
                bool conflict    = false;
                int  batchCount  = 0;

                Db.WithImmediate(conn, tx =>
                {
                    string status;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT status FROM grns WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        var v = cmd.ExecuteScalar();
                        if (v == null) throw new HttpException(404, "grn not found");
                        status = (string)v;
                    }
                    if (status != "pending") { conflict = true; return; }

                    // load lines
                    var lines = new List<GrnLineRequest>();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"SELECT item_id,batch_no,expiry_date,received_qty,free_qty,
                                                   unit_cost_cents,selling_price_cents,wholesale_price_cents
                                            FROM grn_lines WHERE grn_id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        using (var r = cmd.ExecuteReader())
                            while (r.Read())
                                lines.Add(new GrnLineRequest {
                                    ItemId=r.GetInt32(0), BatchNo=r.IsDBNull(1)?null:r.GetString(1),
                                    ExpiryDate=r.IsDBNull(2)?null:r.GetString(2),
                                    ReceivedQty=r.GetInt32(3), FreeQty=r.GetInt32(4),
                                    UnitCostCents=r.GetInt64(5), SellingPriceCents=r.GetInt64(6),
                                    WholesalePriceCents=r.GetInt64(7)
                                });
                    }

                    foreach (var l in lines)
                    {
                        int totalQty = l.ReceivedQty + l.FreeQty;

                        // try find existing batch
                        int? batchId = null;
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "SELECT id FROM batches WHERE item_id=@i AND batch_no=@b LIMIT 1";
                            cmd.Parameters.Add(new SQLiteParameter("@i", l.ItemId));
                            cmd.Parameters.Add(new SQLiteParameter("@b", (object)l.BatchNo ?? DBNull.Value));
                            var v = cmd.ExecuteScalar();
                            if (v != null && v != DBNull.Value) batchId = Convert.ToInt32(v);
                        }

                        if (batchId.HasValue)
                        {
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.Transaction = tx;
                                cmd.CommandText = "UPDATE batches SET remaining_qty=remaining_qty+@q WHERE id=@id";
                                cmd.Parameters.Add(new SQLiteParameter("@q",  totalQty));
                                cmd.Parameters.Add(new SQLiteParameter("@id", batchId.Value));
                                cmd.ExecuteNonQuery();
                            }
                        }
                        else
                        {
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.Transaction = tx;
                                cmd.CommandText = @"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents,grn_id)
                                                    VALUES(@i,@b,@e,@q,@q,@c,@g)";
                                cmd.Parameters.Add(new SQLiteParameter("@i", l.ItemId));
                                cmd.Parameters.Add(new SQLiteParameter("@b", (object)l.BatchNo ?? DBNull.Value));
                                cmd.Parameters.Add(new SQLiteParameter("@e", (object)l.ExpiryDate ?? DBNull.Value));
                                cmd.Parameters.Add(new SQLiteParameter("@q", totalQty));
                                cmd.Parameters.Add(new SQLiteParameter("@c", l.UnitCostCents));
                                cmd.Parameters.Add(new SQLiteParameter("@g", id));
                                cmd.ExecuteNonQuery();
                            }
                            batchCount++;
                        }

                        // new item_prices row
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = @"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,created_by)
                                                VALUES(@i,@c,@s,@w,@u)";
                            cmd.Parameters.Add(new SQLiteParameter("@i", l.ItemId));
                            cmd.Parameters.Add(new SQLiteParameter("@c", l.UnitCostCents));
                            cmd.Parameters.Add(new SQLiteParameter("@s", l.SellingPriceCents));
                            cmd.Parameters.Add(new SQLiteParameter("@w", l.WholesalePriceCents));
                            cmd.Parameters.Add(new SQLiteParameter("@u", info.UserId));
                            cmd.ExecuteNonQuery();
                        }
                    }

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE grns SET status='confirmed' WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        cmd.ExecuteNonQuery();
                    }

                    AuthHandler.AuditLog(conn, info.UserId, "grn_confirm", null, $"{{\"grn_id\":{id}}}");
                });

                if (conflict) throw new HttpException(409, "grn already confirmed");
                return new { id, status = "confirmed", batches_created = batchCount };
            }
        }
    }
}
