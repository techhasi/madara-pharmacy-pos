using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>WP-B routes: purchase orders, reorder suggestions, bulk prices and price comparison.</summary>
    internal static class PurchasingRoutes
    {
        public static void Register(Router r)
        {
            r.Add("GET", "/api/v1/purchase-orders", PurchaseOrderHandler.List);
            r.Add("GET", @"/api/v1/purchase-orders/(?<id>\d+)", PurchaseOrderHandler.Get);
            r.Add("POST", "/api/v1/purchase-orders", PurchaseOrderHandler.Create, 201);
            r.Add("PUT", @"/api/v1/purchase-orders/(?<id>\d+)", PurchaseOrderHandler.Update);
            r.Add("POST", @"/api/v1/purchase-orders/(?<id>\d+)/send", PurchaseOrderHandler.Send);
            r.Add("POST", @"/api/v1/purchase-orders/(?<id>\d+)/cancel", PurchaseOrderHandler.Cancel);
            r.Add("POST", @"/api/v1/purchase-orders/(?<id>\d+)/close", PurchaseOrderHandler.Close);
            r.Add("GET", "/api/v1/reorder-suggestions", Reorder.Suggestions);
            r.Add("GET", "/api/v1/prices/bulk-filters", PriceHandler.Filters);
            r.Add("POST", "/api/v1/prices/bulk-preview", PriceHandler.Preview);
            r.Add("POST", "/api/v1/prices/bulk-apply", PriceHandler.Apply);
            r.Add("GET", "/api/v1/reports/price-comparison", PriceHandler.Comparison);
        }
    }

    /// <summary>A purchase order changes no stock and no dues: only goods received does.</summary>
    public static class PurchaseOrderHandler
    {
        private const int MaxQty = 1_000_000, MaxLines = 500;

        private const string Select = @"
            SELECT p.id, p.supplier_id, s.name, p.status, p.note, p.created_at, u.display_name, p.sent_at,
                   COALESCE((SELECT SUM(l.qty*l.unit_cost_cents) FROM purchase_order_lines l WHERE l.po_id=p.id),0),
                   (SELECT COUNT(*) FROM purchase_order_lines l WHERE l.po_id=p.id)
            FROM purchase_orders p JOIN suppliers s ON s.id=p.supplier_id JOIN users u ON u.id=p.created_by ";

        private static PurchaseOrderDto Map(System.Data.IDataRecord r) => new PurchaseOrderDto
        {
            Id = r.Int(0), PoNo = Number(r.Int(0)), SupplierId = r.Int(1), Supplier = r.Str(2), Status = r.Str(3), Note = r.Str(4),
            CreatedAt = r.Str(5), CreatedBy = r.Str(6), SentAt = r.Str(7), TotalCents = r.Num(8), LineCount = r.Int(9)
        };

        internal static string Number(int id) => "PO" + id.ToString("000000");

        /// <summary>The same people who receive goods: the owner and chosen staff.</summary>
        private static TokenInfo Buyer(RequestContext rc)
        {
            var info = rc.Auth();
            using (var conn = Db.Open()) StockAccess.DemandPurchasing(conn, info);
            return info;
        }

        internal static PurchaseOrderDto Load(SQLiteConnection conn, int id)
        {
            var order = conn.Rows(Select + "WHERE p.id=@id", Map, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "purchase order not found");
            order.Lines = conn.Rows(@"
                SELECT l.item_id, i.code, i.name, i.unit_name, l.pack_size, l.qty, l.received_qty, l.unit_cost_cents
                FROM purchase_order_lines l JOIN items i ON i.id=l.item_id WHERE l.po_id=@id ORDER BY l.id",
                r => new PurchaseOrderLineDto
                {
                    ItemId = r.Int(0), Code = r.Str(1), Name = r.Str(2), UnitName = r.Str(3), PackSize = r.Int(4), Qty = r.Int(5),
                    ReceivedQty = r.Int(6), UnitCostCents = r.Num(7), AmountCents = r.Int(5) * r.Num(7)
                }, ("@id", id));
            return order;
        }

        // ── GET /api/v1/purchase-orders?status=open|all&supplier_id= ─────────
        public static object List(RequestContext rc)
        {
            Buyer(rc);
            bool all = rc.Q("status") == "all";
            using (var conn = Db.Open())
                return new PurchaseOrderList
                {
                    Orders = conn.Rows(Select + @"WHERE (@all=1 OR p.status IN ('draft','sent','part_received'))
                                                    AND (@s=0 OR p.supplier_id=@s) ORDER BY p.id DESC LIMIT 500",
                        Map, ("@all", all ? 1 : 0), ("@s", rc.QInt("supplier_id")))
                };
        }

        public static object Get(RequestContext rc)
        {
            Buyer(rc);
            using (var conn = Db.Open()) return Load(conn, rc.RouteId());
        }

        private static void Check(PurchaseOrderRequest req)
        {
            if (req.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");
            if (req.Lines.Count > MaxLines) throw new HttpException(400, "too many lines");
            if (req.Lines.Any(l => l == null || l.Qty < 1 || l.Qty > MaxQty)) throw new HttpException(400, "invalid quantity");
            if (req.Lines.GroupBy(l => l.ItemId).Any(g => g.Count() > 1)) throw new HttpException(400, "an item is listed twice");
            if (req.Note?.Length > 300) throw new HttpException(400, "note is limited to 300 characters");
        }

        // ── POST /api/v1/purchase-orders ─────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = Buyer(rc);
            var req = rc.Required<PurchaseOrderRequest>();
            Check(req);
            using (var conn = Db.Open())
            {
                PurchaseOrderDto made = null;
                Db.WithImmediate(conn, () =>
                {
                    if (conn.Scalar("SELECT id FROM suppliers WHERE id=@s AND active=1", ("@s", req.SupplierId)) == null)
                        throw new HttpException(422, "supplier not found");
                    int id = req.AppendToDraft
                        ? (int)conn.Long("SELECT COALESCE(MAX(id),0) FROM purchase_orders WHERE supplier_id=@s AND status='draft'", ("@s", req.SupplierId))
                        : 0;
                    var before = id == 0 ? null : Load(conn, id);
                    if (id == 0)
                        id = (int)conn.Insert("INSERT INTO purchase_orders(supplier_id,note,created_by) VALUES(@s,@n,@u)",
                            ("@s", req.SupplierId), ("@n", req.Note?.Trim()), ("@u", info.UserId));
                    foreach (var line in req.Lines) Put(conn, id, req.SupplierId, line, add: true);
                    if (conn.Long("SELECT COUNT(*) FROM purchase_order_lines WHERE po_id=@p", ("@p", id)) > MaxLines)
                        throw new HttpException(409, $"the draft order {Number(id)} would have more than {MaxLines} items: mark it sent, then add the rest to a new order", "po_full");
                    made = Load(conn, id);
                    Audit.Write(conn, info.UserId, before == null ? "po_create" : "po_update", "purchase_order", id,
                        before == null ? null : Trail(before), Trail(made));
                });
                return made;
            }
        }

        /// <summary>One line, at the supplier's last cost. Runs inside the caller's BEGIN IMMEDIATE.</summary>
        private static void Put(SQLiteConnection conn, int order, int supplier, PurchaseOrderRequestLine line, bool add)
        {
            var pack = conn.Scalar(@"SELECT CASE WHEN order_pack_size>1 THEN order_pack_size ELSE pack_size END
                                     FROM items WHERE id=@i AND active=1", ("@i", line.ItemId))
                       ?? throw new HttpException(422, "item not found");
            (string, object)[] p =
            {
                ("@p", order), ("@i", line.ItemId), ("@q", line.Qty), ("@k", pack), ("@c", LastCost(conn, supplier, line.ItemId))
            };
            if (add && conn.Exec("UPDATE purchase_order_lines SET qty=qty+@q, unit_cost_cents=@c WHERE po_id=@p AND item_id=@i", p) > 0)
            {
                if (conn.Long("SELECT qty FROM purchase_order_lines WHERE po_id=@p AND item_id=@i", p) > MaxQty)
                    throw new HttpException(400, "invalid quantity");
                return;
            }
            conn.Exec("INSERT INTO purchase_order_lines(po_id,item_id,qty,pack_size,unit_cost_cents) VALUES(@p,@i,@q,@k,@c)", p);
        }

        /// <summary>What this supplier last charged for one unit, or else the item's current cost.</summary>
        private static long LastCost(SQLiteConnection conn, int supplier, int item)
        {
            var cost = conn.Scalar(@"SELECT l.unit_cost_cents FROM grn_lines l JOIN grns g ON g.id=l.grn_id
                                     WHERE g.status='confirmed' AND g.supplier_id=@s AND l.item_id=@i AND l.received_qty>0
                                     ORDER BY g.invoice_date DESC, g.id DESC, l.id DESC LIMIT 1", ("@s", supplier), ("@i", item));
            return cost != null ? Convert.ToInt64(cost)
                : conn.Long("SELECT cost_cents FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1", ("@i", item));
        }

        private static object Trail(PurchaseOrderDto o) => new
        {
            supplier_id = o.SupplierId, status = o.Status, note = o.Note,
            lines = o.Lines.Select(l => new { item_id = l.ItemId, qty = l.Qty }).ToList()
        };

        // ── PUT /api/v1/purchase-orders/{id} ─────────────────────────────────
        public static object Update(RequestContext rc)
        {
            var info = Buyer(rc);
            int id = rc.RouteId();
            var req = rc.Required<PurchaseOrderRequest>();
            Check(req);
            using (var conn = Db.Open())
            {
                PurchaseOrderDto after = null;
                Db.WithImmediate(conn, () =>
                {
                    var before = Load(conn, id);
                    if (before.Status != "draft") throw new HttpException(409, "only a draft order can be changed", "not_draft");
                    conn.Exec("UPDATE purchase_orders SET note=@n WHERE id=@id", ("@n", req.Note?.Trim()), ("@id", id));
                    conn.Exec("DELETE FROM purchase_order_lines WHERE po_id=@id", ("@id", id));
                    foreach (var line in req.Lines) Put(conn, id, before.SupplierId, line, add: false);
                    after = Load(conn, id);
                    Audit.Write(conn, info.UserId, "po_update", "purchase_order", id, Trail(before), Trail(after));
                });
                return after;
            }
        }

        public static object Send(RequestContext rc)
            => Move(rc, "sent", "po_send", "sent_at", "only a draft order can be marked sent", "draft");

        public static object Cancel(RequestContext rc)
            => Move(rc, "cancelled", "po_cancel", "closed_at", "only a draft or sent order can be cancelled", "draft", "sent");

        /// <summary>A part received order stays open until closed by hand (OQ-113).</summary>
        public static object Close(RequestContext rc)
            => Move(rc, "closed", "po_close", "closed_at", "only a part received order can be closed", "part_received");

        private static object Move(RequestContext rc, string to, string action, string stamp, string refusal, params string[] from)
        {
            var info = Buyer(rc);
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                PurchaseOrderDto after = null;
                Db.WithImmediate(conn, () =>
                {
                    var before = Load(conn, id);
                    if (!from.Contains(before.Status)) throw new HttpException(409, refusal, "wrong_status");
                    conn.Exec($"UPDATE purchase_orders SET status=@s, {stamp}=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=@id",
                        ("@s", to), ("@id", id));
                    after = Load(conn, id);
                    Audit.Write(conn, info.UserId, action, "purchase_order", id, new { status = before.Status }, new { status = to });
                });
                return after;
            }
        }

        // ── goods received against an order ──────────────────────────────────
        /// <summary>Goods can be received against a sent order of the same supplier.</summary>
        internal static void DemandReceivable(SQLiteConnection conn, int order, int supplier)
        {
            var row = conn.Rows("SELECT supplier_id, status FROM purchase_orders WHERE id=@id",
                r => new { Supplier = r.Int(0), Status = r.Str(1) }, ("@id", order)).FirstOrDefault()
                ?? throw new HttpException(422, "purchase order not found");
            if (row.Supplier != supplier) throw new HttpException(422, "the purchase order is for another supplier", "po_supplier");
            if (row.Status != "sent" && row.Status != "part_received")
                throw new HttpException(409, "the purchase order is not open for receiving: mark it sent first", "po_not_open");
        }

        /// <summary>
        /// Adds a confirmed goods received note's paid units to its order (OQ-140: bonus units are not counted).
        /// Runs inside the confirm's BEGIN IMMEDIATE.
        /// </summary>
        internal static void Received(SQLiteConnection conn, int grn, int userId)
        {
            int order = (int)conn.Long("SELECT COALESCE(purchase_order_id,0) FROM grns WHERE id=@g", ("@g", grn));
            if (order == 0) return;
            conn.Exec(@"UPDATE purchase_order_lines SET received_qty = received_qty + COALESCE(
                            (SELECT SUM(g.received_qty) FROM grn_lines g WHERE g.grn_id=@g AND g.item_id=purchase_order_lines.item_id),0)
                        WHERE po_id=@p", ("@g", grn), ("@p", order));
            // a cancelled or closed order keeps its status; the goods are still real
            conn.Exec(@"UPDATE purchase_orders SET status = CASE
                            WHEN NOT EXISTS(SELECT 1 FROM purchase_order_lines WHERE po_id=@p AND received_qty<qty) THEN 'received'
                            WHEN EXISTS(SELECT 1 FROM purchase_order_lines WHERE po_id=@p AND received_qty>0) THEN 'part_received'
                            ELSE status END
                        WHERE id=@p AND status IN ('sent','part_received')", ("@p", order));
            conn.Exec(@"UPDATE purchase_orders SET closed_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=@p AND status='received'",
                ("@p", order));
            Audit.Write(conn, userId, "po_receive", "purchase_order", order,
                after: new { grn_id = grn, status = conn.Text("SELECT status FROM purchase_orders WHERE id=@p", ("@p", order)) });
        }
    }
}
