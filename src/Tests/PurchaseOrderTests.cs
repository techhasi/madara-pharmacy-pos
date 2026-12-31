using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    public sealed class PurchaseOrderTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private int Supplier(Session s, string name) => (int)s.Ok("suppliers", new { name })["id"];

        private static object Order(int supplier, params (int Item, int Qty)[] lines)
            => new { supplier_id = supplier, lines = lines.Select(l => new { item_id = l.Item, qty = l.Qty }).ToArray() };

        /// <summary>Goods received for one item at the given cost per unit, confirmed unless told otherwise.</summary>
        private static int Receive(Session s, int supplier, int item, int qty, long cost, int? order, string invoice, int free = 0, bool confirm = true)
        {
            int id = (int)s.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = invoice, invoice_date = TestService.Date(0), purchase_order_id = order,
                invoice_gross_cents = qty * cost, invoice_discount_cents = 0, invoice_total_cents = qty * cost,
                lines = new[] { new { item_id = item, batch_no = invoice, expiry_date = TestService.Date(300), received_qty = qty, free_qty = free,
                                      unit_cost_cents = cost, selling_price_cents = 2500, wholesale_price_cents = 2400 } }
            })["id"];
            if (confirm) s.Ok($"grns/{id}/confirm");
            return id;
        }

        private JObject Get(Session s, int order) => s.Get("purchase-orders/" + order).Body;

        [Fact]
        public void Order_is_priced_at_the_last_cost_and_changes_no_stock_or_dues()
        {
            var item = _t.Stock(qty: 10, cost: 2000);
            var owner = _t.Login("owner", "O1");
            int supplier = (int)_t.Count("SELECT supplier_id FROM grns LIMIT 1");
            long stock = _t.Count("SELECT SUM(remaining_qty) FROM batches"), dues = _t.Count("SELECT SUM(invoice_total_cents) FROM grns");

            var r = owner.Post("purchase-orders", Order(supplier, (item.Item, 25)));
            Assert.Equal(201, r.Status);
            Assert.Equal("PO000001", (string)r.Body["po_no"]);
            Assert.Equal("draft", (string)r.Body["status"]);
            Assert.Equal(2000, (long)r.Body["lines"][0]["unit_cost_cents"]);
            Assert.Equal(50000, (long)r.Body["total_cents"]);
            owner.Ok("purchase-orders/1/send");
            Assert.Equal(stock, _t.Count("SELECT SUM(remaining_qty) FROM batches"));
            Assert.Equal(dues, _t.Count("SELECT SUM(invoice_total_cents) FROM grns"));
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM audit_log WHERE entity_type='purchase_order'"));
        }

        [Fact]
        public void Only_the_owner_and_chosen_staff_handle_orders()
        {
            var item = _t.Stock();
            foreach (var role in new[] { "preparer", "cashier", "assistant", "pharmacist" })
            {
                var s = _t.Login(role, "X-" + role);
                Assert.Equal(403, s.Get("purchase-orders").Status);
                Assert.Equal(403, s.Post("purchase-orders", Order(1, (item.Item, 1))).Status);
            }
            _t.Sql("UPDATE users SET can_manage_stock=1 WHERE username='preparer'");
            var chosen = _t.Login("preparer", "P1");
            Assert.Equal(201, chosen.Post("purchase-orders", Order(1, (item.Item, 1))).Status);
        }

        [Fact]
        public void Bad_orders_are_refused_and_only_drafts_change()
        {
            var item = _t.Stock();
            var owner = _t.Login("owner", "O1");
            Assert.Equal(400, owner.Post("purchase-orders", Order(1)).Status);
            Assert.Equal(400, owner.Post("purchase-orders", Order(1, (item.Item, 0))).Status);
            Assert.Equal(400, owner.Post("purchase-orders", Order(1, (item.Item, 1), (item.Item, 2))).Status);
            Assert.Equal(422, owner.Post("purchase-orders", Order(99, (item.Item, 1))).Status);
            Assert.Equal(422, owner.Post("purchase-orders", Order(1, (999, 1))).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM purchase_orders"));      // nothing half made

            int id = (int)owner.Ok("purchase-orders", Order(1, (item.Item, 5)))["id"];
            var changed = owner.Send("PUT", "/api/v1/purchase-orders/" + id, Order(1, (item.Item, 8)));
            Assert.Equal(200, changed.Status);
            Assert.Equal(8, (int)changed.Body["lines"][0]["qty"]);
            Assert.Equal(409, owner.Post($"purchase-orders/{id}/close").Status);
            owner.Ok($"purchase-orders/{id}/send");
            Assert.Equal(409, owner.Send("PUT", "/api/v1/purchase-orders/" + id, Order(1, (item.Item, 1))).Status);
            Assert.Equal(409, owner.Post($"purchase-orders/{id}/send").Status);
            owner.Ok($"purchase-orders/{id}/cancel");
            Assert.Equal("cancelled", (string)Get(owner, id)["status"]);
            Assert.Equal(409, owner.Post($"purchase-orders/{id}/cancel").Status);
        }

        [Fact]
        public void Receiving_adds_to_the_order_and_closes_it_when_full()
        {
            var item = _t.Stock();
            var owner = _t.Login("owner", "O1");
            int other = Supplier(owner, "Other");
            int id = (int)owner.Ok("purchase-orders", Order(1, (item.Item, 100)))["id"];

            // a draft cannot be received, nor another supplier's order
            Assert.Contains("mark it sent first", Assert.Throws<Xunit.Sdk.TrueException>(() => Receive(owner, 1, item.Item, 1, 100, id, "D1")).Message);
            owner.Ok($"purchase-orders/{id}/send");
            Assert.Contains("another supplier", Assert.Throws<Xunit.Sdk.TrueException>(() => Receive(owner, other, item.Item, 1, 100, id, "D2")).Message);

            // unconfirmed goods change nothing; bonus units do not count (OQ-140)
            int grn = Receive(owner, 1, item.Item, 60, 100, id, "G1", free: 5, confirm: false);
            Assert.Equal(0, (int)Get(owner, id)["lines"][0]["received_qty"]);
            owner.Ok($"grns/{grn}/confirm");
            Assert.Equal("part_received", (string)Get(owner, id)["status"]);
            Assert.Equal(60, (int)Get(owner, id)["lines"][0]["received_qty"]);
            Assert.Equal(409, owner.Post($"purchase-orders/{id}/cancel").Status);
            Assert.Equal(409, owner.Post($"grns/{grn}/confirm").Status);      // cannot count twice
            Assert.Equal(60, (int)Get(owner, id)["lines"][0]["received_qty"]);

            Receive(owner, 1, item.Item, 40, 100, id, "G2");
            Assert.Equal("received", (string)Get(owner, id)["status"]);
            Assert.Empty((JArray)owner.Get("purchase-orders").Body["orders"]);
            Assert.Single((JArray)owner.Get("purchase-orders?status=all").Body["orders"]);
        }

        [Fact]
        public void A_part_received_order_stays_open_until_closed_by_hand()
        {
            var item = _t.Stock();
            var owner = _t.Login("owner", "O1");
            int id = (int)owner.Ok("purchase-orders", Order(1, (item.Item, 100)))["id"];
            owner.Ok($"purchase-orders/{id}/send");
            Receive(owner, 1, item.Item, 10, 100, id, "G1");
            Assert.Single((JArray)owner.Get("purchase-orders").Body["orders"]);
            owner.Ok($"purchase-orders/{id}/close");
            Assert.Equal("closed", (string)Get(owner, id)["status"]);
            Assert.Empty((JArray)owner.Get("purchase-orders").Body["orders"]);
        }

        [Fact]
        public void Append_to_draft_adds_to_the_suppliers_draft()
        {
            var a = _t.Stock();
            var b = _t.Stock();
            var owner = _t.Login("owner", "O1");
            object Append(int item, int qty) => new { supplier_id = 1, append_to_draft = true, lines = new[] { new { item_id = item, qty } } };
            owner.Ok("purchase-orders", Append(a.Item, 5));
            owner.Ok("purchase-orders", Append(a.Item, 5));
            var po = owner.Ok("purchase-orders", Append(b.Item, 2));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM purchase_orders"));
            Assert.Equal(new[] { 10, 2 }, po["lines"].Select(l => (int)l["qty"]));
        }

        // ── migration ────────────────────────────────────────────────────────
        private static string Columns(SQLiteConnection conn)
            => string.Join(";", new[] { "purchase_orders", "purchase_order_lines", "grns", "item_prices" }.Select(t => t + ":" +
                string.Join(",", conn.Rows($"SELECT name||' '||type||' '||\"notnull\"||' '||COALESCE(dflt_value,'') FROM pragma_table_info('{t}')",
                    r => r.Str(0)))));

        [Fact]
        public void An_append_past_500_lines_is_refused_whole()
        {
            var a = _t.Stock();
            var b = _t.Stock();
            var owner = _t.Login("owner", "O1");
            object Append(int item) => new { supplier_id = 1, append_to_draft = true, lines = new[] { new { item_id = item, qty = 1 } } };
            owner.Ok("purchase-orders", Append(a.Item));
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<499)
                     INSERT INTO items(code,name) SELECT 'F'||i, 'Filler '||i FROM n");
            _t.Sql("INSERT INTO purchase_order_lines(po_id,item_id,qty) SELECT 1,id,1 FROM items WHERE code LIKE 'F%'");
            var r = owner.Post("purchase-orders", Append(b.Item));
            Assert.Equal(409, r.Status);
            Assert.Equal("po_full", r.Code);
            Assert.Equal(500, _t.Count("SELECT COUNT(*) FROM purchase_order_lines"));
            owner.Ok("purchase-orders", Append(a.Item));      // more of a listed item is still fine
        }

        [Fact]
        public void A_version_10_database_upgrades_to_the_same_columns_and_twice_changes_nothing()
        {
            string schema;
            using (var s = typeof(ServiceHost).Assembly.GetManifestResourceStream("schema.sql"))
            using (var reader = new StreamReader(s)) schema = reader.ReadToEnd();
            // the schema as it was before this package: its own section taken out
            int start = schema.IndexOf("-- R2/R3 WP-B", StringComparison.Ordinal);
            Assert.True(start > 0);
            int end = schema.IndexOf("-- R2/R3 WP-", start + 10, StringComparison.Ordinal);
            string before = schema.Substring(0, start) + (end > 0 ? schema.Substring(end) : "");

            string path = Path.Combine(_t.DataDir, "old.db");
            string fresh = _t.Sql(Columns);
            using (var conn = new SQLiteConnection("Data Source=" + path + ";Pooling=False"))
            {
                conn.Open();
                foreach (var statement in Db.SplitSql(before).Where(x => !x.StartsWith("PRAGMA"))) conn.Exec(statement);
                conn.Exec("PRAGMA user_version = 10");
                Upgrade12.Apply(conn);
                Assert.Equal(12, conn.Long("PRAGMA user_version"));
                Assert.Equal(fresh, Columns(conn));
                Assert.Equal(2, conn.Long("SELECT COUNT(*) FROM settings WHERE key LIKE 'reorder%'"));
                conn.Exec("UPDATE settings SET value='45' WHERE key='reorder_sales_days'");
                Upgrade12.Apply(conn);
                Assert.Equal(fresh, Columns(conn));
                Assert.Equal("45", conn.Text("SELECT value FROM settings WHERE key='reorder_sales_days'"));
                // a later version is never lowered
                conn.Exec("PRAGMA user_version = 15");
                Upgrade12.Apply(conn);
                Assert.Equal(15, conn.Long("PRAGMA user_version"));
            }
        }
    }
}
