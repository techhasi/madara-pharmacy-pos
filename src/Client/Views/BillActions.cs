using System;
using System.Globalization;
using System.Linq;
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
            Ui.Details(Describe(bill));
        }

        public static DetailSheet Describe(BillDetail bill)
        {
            var sheet = new DetailSheet($"Invoice no {bill.BillNo}").Field("Status", bill.Status);
            if (bill.Type == "wholesale") sheet.Field("Type", "Wholesale").Field("Buyer", bill.BuyerName);
            if (bill.OrderNo != null) sheet.Field("Order no", bill.OrderNo);
            if (bill.PrescriptionDeleted) sheet.Field("Prescription", "Deleted");
            sheet.Field("Paid at", Fmt.Time(bill.PaidAt)).Field("Cashier", bill.Cashier);
            sheet.Section("Items").Columns("Item", "Batch", "Qty:r", "Rs:r");
            foreach (var l in bill.Lines) sheet.Row(l.Name, l.BatchNo, l.Qty, Money.Format(l.LineTotalCents));
            sheet.Section("Payment");
            if (bill.DiscountCents > 0) sheet.Field("Discount", $"{Money.Format(bill.DiscountCents)} {bill.DiscountReason}".Trim());
            sheet.Field("Net Rs", Money.Format(bill.NetCents));
            foreach (var p in bill.Payments)
                sheet.Field($"Paid {Printing.Method(p)}{(p.Method == "credit" && bill.CustomerId == null ? " (no account)" : "")}", Money.Format(p.AmountCents));
            return sheet;
        }

        /// <summary>Owner only, as the service enforces. True when the bill was cancelled.</summary>
        /// <summary>Card and pay later money is never given back in cash, so such a bill is offered none.</summary>
        private static string CashBack(BillDetail bill)
        {
            string no = "No cash refund on money paid by card or pay later.";
            if (!bill.Payments.Any(p => p.Method == "card" || p.Method == "credit"))
                return "If you give cash back, refund it against this credit note under Customer return.";
            return bill.Payments.All(p => p.Method == "card" || p.Method == "credit") ? no
                : no + "\nThe rest can be refunded against this credit note under Customer return.";
        }

        public static async Task<bool> Cancel(Api api, BillDetail bill)
        {
            var items = string.Join("\n", bill.Lines.Select(l => $"{l.Qty} x {l.Name}"));
            var v = Ui.Ask($"Cancel {bill.BillNo} - Rs {Money.Format(bill.NetCents)}", new[]
            {
                Field.Text("reason", "Reason"), Field.Flag("stock", "Put the items back into stock", bill.Status == "paid")
            });
            if (v == null) return false;
            if (v["reason"].Trim() == "") { Ui.Error("Enter a reason."); return false; }
            if (!Ui.ConfirmDestructive($"Cancel {bill.BillNo}?\n{items}")) return false;

            bool back = v["stock"] == "1";
            var r = await api.Post<JObject>($"bills/{bill.Id}/cancel", new BillCancelRequest { Reason = v["reason"], ReturnToStock = back });
            var note = r["credit_note"].ToObject<CreditNoteResponse>();
            Printing.Print("Credit note " + note.CnNo, Printing.CreditVoucher(note, v["reason"], api.DisplayName));
            Ui.Info($"{bill.BillNo} cancelled.\nCredit note {note.CnNo} for Rs {Money.Format(note.TotalCents)}.\n" +
                    (back ? "The items are back in stock.\n" : "The items were not put back into stock.\n") +
                    ((long?)r["account_reversed_cents"] > 0 ? $"Rs {Money.Format((long)r["account_reversed_cents"])} was taken off the pay later account.\n" : "") +
                    CashBack(bill) + BroughtBack(note));
            return true;
        }

        /// <summary>Said when a return to stock touched a product that was not on sale; empty otherwise.</summary>
        internal static string BroughtBack(CreditNoteResponse note)
            => string.Concat(note.BroughtBack.Select(name => $"\n{name} had been removed from Products. It is back, because units went back into stock."))
               + string.Concat(note.SwitchedOff.Select(name => $"\n{name} is switched off for sale. The units are in stock but cannot be sold until Active is ticked on the product."));
    }
}
