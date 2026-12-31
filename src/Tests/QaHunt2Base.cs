using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;
using static Madara.Tests.TestService;

namespace Madara.Tests
{
    /// <summary>Arranging sales, goods received, counts and claims for the second QA hunt (Release 2 and 3).</summary>
    public abstract class QaHunt2Base : IDisposable
    {
        protected readonly TestService _t = new TestService();
        public virtual void Dispose() => _t.Dispose();

        protected Session Owner() => _t.Login("owner", "O1");

        protected static Reply Put(Session s, string path, object body) => s.Send("PUT", "/api/v1/" + path, body);

        protected static JObject Get(Session s, string path)
        {
            var r = s.Get(path);
            Assert.True(r.Status == 200, $"GET {path} -> {r.Status} {r.Body}");
            return r.Body;
        }

        protected JObject Sell(Session till, (int Item, int Batch) x, int qty = 1, long price = 2500, string method = "cash")
        {
            var slip = _t.Login("assistant", "SLIPS").Ok("slips", new { lines = new[] { Line(x, qty, price) } });
            return till.Ok("bills", new
            {
                slip_id = (int)slip["id"],
                payments = new[] { new { method, amount_cents = qty * price, card_company = method == "card" ? "Visa" : null } }
            });
        }

        protected string Code((int Item, int Batch) x)
            => _t.Sql(c => Madara.Service.Db.Text(c, $"SELECT code FROM items WHERE id={x.Item}"));

        protected int SupplierId() => (int)_t.Count("SELECT MIN(id) FROM suppliers");

        /// <summary>A goods received note of one line, saved but not confirmed.</summary>
        protected int SaveGrn(Session owner, int supplier, int item, string batchNo, int qty, long cost = 2000, int? order = null)
            => (int)owner.Ok("grns", new
            {
                supplier_id = supplier, invoice_no = "H" + Guid.NewGuid().ToString("N").Substring(0, 10), invoice_date = Date(0),
                invoice_gross_cents = qty * cost, invoice_discount_cents = 0, invoice_total_cents = qty * cost,
                purchase_order_id = order,
                lines = new[] { new { item_id = item, batch_no = batchNo, expiry_date = Date(365), ordered_qty = qty, received_qty = qty,
                                      free_qty = 0, unit_cost_cents = cost, selling_price_cents = 2500L, wholesale_price_cents = 2500L } }
            })["id"];

        // ── stock counts ──
        protected static int NewCount(Session s, int? supplier = null)
            => (int)s.Ok("stock-counts", new { name = "Count", scope = supplier == null ? "all" : "supplier", supplier_id = supplier })["id"];

        protected JToken Listed(Session s, int count, (int Item, int Batch) x)
            => Get(s, $"stock-counts/{count}/batches?q={Code(x)}")["batches"].FirstOrDefault(b => (int)b["batch_id"] == x.Batch);

        protected void Counted(Session s, int count, (int Item, int Batch) x, int qty)
        {
            var r = Put(s, $"stock-counts/{count}/lines",
                new { lines = new[] { new { batch_id = x.Batch, counted_qty = qty, seen = (string)Listed(s, count, x)["seen"] } } });
            Assert.True(r.Status == 200, r.Status + " " + r.Body);
        }

        protected static string Revision(Session s, int count) => (string)Get(s, $"stock-counts/{count}?review=true")["revision"];

        // ── claims ──
        protected int Claim(Session s, JObject bill, string patient = "Nimal Perera", string member = "M-1")
        {
            var owner = Owner();
            var list = Get(owner, "insurers")["insurers"];
            int insurer = list.Any() ? (int)list[0]["id"] : (int)owner.Ok("insurers", new { name = "Ceylinco", active = true })["id"];
            return (int)s.Ok("claims", new { bill_id = (int)bill["id"], insurer_id = insurer, member_no = member, patient_name = patient })["id"];
        }
    }
}
