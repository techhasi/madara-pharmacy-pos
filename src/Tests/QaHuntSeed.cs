using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>
    /// An awkward shop: Sinhala and very long names, several batches per item (one expired, one expiring today,
    /// one near expiry), a price that does not divide evenly, a partly returned bill and an open slip.
    /// </summary>
    internal static class QaSeed
    {
        public const string Sinhala = "\u0DB4\u0DD0\u0DBB\u0DC3\u0DD2\u0DA7\u0DB8\u0DDD\u0DBD\u0DCA 500mg";
        public static readonly string LongName = "Extra long medicine name " + new string('x', 400);

        public static int Supplier(Session owner, string name)
        {
            var found = ((JArray)owner.Get("suppliers").Body["suppliers"]).FirstOrDefault(s => (string)s["name"] == name);
            return found != null ? (int)found["id"] : (int)owner.Ok("suppliers", new { name })["id"];
        }

        public static int Item(Session owner, string code, string name, bool nonReturnable = false)
            => (int)owner.Ok("items", new { code, name, is_non_returnable = nonReturnable })["id"];

        /// <summary>Receives one batch through the real goods received flow and returns the GRN id.</summary>
        public static int Receive(TestService t, Session owner, int item, string batchNo, int expiryDays, int qty,
                                  long price = 2500, long cost = 2000, int? supplier = null)
        {
            int from = supplier ?? Supplier(owner, "Supplier");
            var grn = owner.Ok("grns", new
            {
                supplier_id = from, invoice_no = "QA-" + batchNo + "-" + from, invoice_date = TestService.Date(0),
                invoice_gross_cents = qty * cost, invoice_discount_cents = 0, invoice_total_cents = qty * cost,
                lines = new[] { new { item_id = item, batch_no = batchNo, expiry_date = TestService.Date(Math.Max(expiryDays, 0)),
                                      ordered_qty = qty, received_qty = qty, free_qty = 0, unit_cost_cents = cost,
                                      selling_price_cents = price, wholesale_price_cents = price } }
            });
            int id = (int)grn["id"];
            owner.Ok($"grns/{id}/confirm");
            if (expiryDays < 0)
                t.Sql($"UPDATE batches SET expiry_date='{TestService.Date(expiryDays)}' WHERE item_id={item} AND batch_no='{batchNo}'");
            return id;
        }

        public static (int Item, int Batch) Batch(TestService t, int item, string batchNo)
            => (item, (int)t.Count($"SELECT id FROM batches WHERE item_id={item} AND batch_no='{batchNo}'"));

        /// <summary>Slip and bill paid in cash on the till, returning the bill.</summary>
        public static JObject Sell(Session till, (int Item, int Batch) s, int qty, long price = 2500)
        {
            var slip = till.Ok("slips", new { lines = new[] { TestService.Line(s, qty, price) } });
            return till.Ok("bills", new { slip_id = (int)slip["id"], type = "retail", payments = TestService.Cash(price * qty) });
        }

        public class Shop
        {
            public Session Owner, Till;
            public int Paracetamol, Amoxicillin, Sachet;
        }

        public static Shop Awkward(TestService t)
        {
            var shop = new Shop { Owner = t.Login("owner", "QA-OWNER"), Till = t.Till("QA-TILL") };
            var o = shop.Owner;
            shop.Paracetamol = Item(o, "QA-PARA", Sinhala);
            shop.Amoxicillin = Item(o, "QA-AMOX", LongName);
            shop.Sachet = Item(o, "QA-SACH", "O'Brien's \"sachet\" 100% =SUM(A1) _x");
            foreach (var (no, days) in new[] { ("OLD", -1), ("TODAY", 0), ("SOON", 5), ("LATE", 400) })
                Receive(t, o, shop.Paracetamol, no, days, 10, price: 333, cost: 251);
            Receive(t, o, shop.Amoxicillin, "A1", 45, 100, price: 999999, cost: 700001);
            Receive(t, o, shop.Sachet, "S1", 90, 3, price: 1, cost: 1);

            var today = Batch(t, shop.Paracetamol, "TODAY");
            var bill = Sell(shop.Till, today, 4, 333);
            o.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "partial",
                lines = new[] { new { item_id = shop.Paracetamol, batch_id = today.Batch, qty = 1, unit_price_cents = 333, return_stock = true } }
            });
            shop.Till.Ok("slips", new { lines = new[] { TestService.Line(Batch(t, shop.Amoxicillin, "A1"), 2, 999999) } });
            return shop;
        }
    }
}
