using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Looking a bill up and cancelling it, the same from the Cashier menu, Bills and Reports.</summary>
    internal static class BillActions
    {
        public static Task<BillDetail> ByInvoice(Api api, string billNo)
            => api.Get<BillDetail>("bills?bill_no=" + Uri.EscapeDataString(billNo.Trim()));

        /// <summary>Asks for an invoice or order number and shows that bill; nothing can be changed.</summary>
        public static async Task Inquiry(Api api)
        {
            var v = Ui.Ask("Bill inquiry", new[]
            {
                Field.Text("no", "Invoice no or order no"),
                Field.Text("date", "Day of the order no", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            });
            if (v == null) return;
            string no = v["no"].Trim();
            if (no == "") { Ui.Error("Enter an invoice number or an order number."); return; }
            var bill = int.TryParse(no, out int order)
                ? await api.Get<BillDetail>($"bills?order_no={order}&date={Uri.EscapeDataString(v["date"].Trim())}")
                : await ByInvoice(api, no);
            Ui.Info(Describe(bill));
        }

        public static string Describe(BillDetail bill)
        {
            var text = new StringBuilder($"Invoice no {bill.BillNo} - {bill.Status}\n");
            if (bill.Type == "wholesale") text.Append($"Wholesale - buyer {bill.BuyerName}\n");
            if (bill.OrderNo != null) text.Append($"Order no {bill.OrderNo}\n");
            text.Append($"{Fmt.Time(bill.PaidAt)}, cashier {bill.Cashier}\n\n");
            foreach (var l in bill.Lines) text.Append($"{l.Qty} x {l.Name} (batch {l.BatchNo})   {Money.Format(l.LineTotalCents)}\n");
            text.Append('\n');
            if (bill.DiscountCents > 0) text.Append($"Discount {Money.Format(bill.DiscountCents)} {bill.DiscountReason}\n");
            text.Append($"Net Rs {Money.Format(bill.NetCents)}");
            foreach (var p in bill.Payments)
                text.Append($"\nPaid {Printing.Method(p)}{(p.Method == "credit" && bill.CustomerId == null ? " (no account)" : "")} {Money.Format(p.AmountCents)}");
            return text.ToString();
        }

        /// <summary>Owner only, as the service enforces. True when the bill was cancelled.</summary>
        public static async Task<bool> Cancel(Api api, BillDetail bill)
        {
            var items = string.Join("\n", bill.Lines.Select(l => $"{l.Qty} x {l.Name}"));
            var v = Ui.Ask($"Cancel {bill.BillNo} - Rs {Money.Format(bill.NetCents)}", new[]
            {
                Field.Text("reason", "Reason"), Field.Flag("stock", "Put the items back into stock", bill.Status == "paid")
            });
            if (v == null) return false;
            if (v["reason"].Trim() == "") { Ui.Error("Enter a reason."); return false; }
            if (!Ui.Confirm($"Cancel {bill.BillNo}?\n{items}")) return false;

            bool back = v["stock"] == "1";
            var r = await api.Post<JObject>($"bills/{bill.Id}/cancel", new BillCancelRequest { Reason = v["reason"], ReturnToStock = back });
            var note = r["credit_note"].ToObject<CreditNoteResponse>();
            Printing.Print("Credit note " + note.CnNo, Printing.CreditVoucher(note, v["reason"], api.DisplayName));
            Ui.Info($"{bill.BillNo} cancelled.\nCredit note {note.CnNo} for Rs {Money.Format(note.TotalCents)}.\n" +
                    (back ? "The items are back in stock.\n" : "The items were not put back into stock.\n") +
                    ((long?)r["account_reversed_cents"] > 0 ? $"Rs {Money.Format((long)r["account_reversed_cents"])} was taken off the pay later account.\n" : "") +
                    "If you give cash back, refund it against this credit note under Customer return.");
            return true;
        }
    }
}
