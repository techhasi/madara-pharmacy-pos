using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>Saved bills by day and status, with details and a marked copy of the receipt.</summary>
    public class BillsView : View
    {
        public override string Title => "Bills";
        public override string MenuText => "Bills / reprint";

        internal readonly TextBox From, To, Number;
        internal readonly ListView List;
        internal readonly Label Summary;
        internal readonly FilterBar Filters;
        private readonly Label _none = EmptyNote.Make("No bills found. Change the dates or the invoice number, then press Show.");

        /// <summary>"cash,credit" as the service sends it, in the words on the cashier's tiles.</summary>
        internal static string PaidBy(string methods)
            => string.Join(", ", (methods ?? "").Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries).Select(ReportView.MethodName));

        public BillsView(Api api) : base(api)
        {
            string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            From = Make.Box(96, () => Run(LoadData));
            To = Make.Box(96, () => Run(LoadData));
            From.Text = To.Text = today;
            Number = Make.Box(120, () => Run(LoadData));
            List = Make.Grid("Invoice no:100", "Order:65:r", "Paid at:140", "Cashier:150", "Units:65:r", "Paid by:110", "Net Rs:100:r", "Status:90");
            ColumnFit.Keep(List, 3, 100, "Units", "Paid by", "Order");
            Summary = Make.Label("");
            Filters = new FilterBar(() => Run(LoadData), ("", "All"), ("paid", "To dispense"), ("dispensed", "Dispensed"), ("cancelled", "Cancelled"));

            var top = Make.Row(DockStyle.Top, Make.Field("From", From), Make.Field("To", To), Make.Field("Invoice no", Number),
                Make.Button("Show", () => Run(LoadData), Theme.Accent), Make.Button("Details", () => Run(Details)));
            if (api.Is("cashier", "owner")) top.Controls.Add(Make.Button("Reprint", () => Run(Reprint)));
            if (api.Is("owner")) top.Controls.Add(Make.Button("Cancel bill", () => Run(CancelBill), Color.Firebrick));

            List.Controls.Add(_none);
            Controls.Add(Make.Fill(List));
            Controls.Add(Filters);
            Controls.Add(top);
            Controls.Add(Make.Row(DockStyle.Bottom, Summary));
            List.ItemActivate += (s, e) => Run(Details);
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            var r = await Api.Get<BillListResponse>($"bills?from={Uri.EscapeDataString(From.Text.Trim())}&to={Uri.EscapeDataString(To.Text.Trim())}" +
                                                    $"&status={Filters.Current}&q={Uri.EscapeDataString(Number.Text.Trim())}");
            int Of(string status) => r.Counts.TryGetValue(status, out var n) ? n : 0;
            Filters.Counts(r.Counts.Values.Sum(), Of("paid"), Of("dispensed"), Of("cancelled"));
            List.Items.Clear();
            foreach (var b in r.Bills)
            {
                var row = List.Add(b, b.BillNo, b.OrderNo, Fmt.Time(b.PaidAt), b.Cashier, b.Units, PaidBy(b.Methods), Money.Format(b.NetCents), b.Status);
                if (b.Status == "cancelled") row.ForeColor = Theme.Muted;
            }
            Theme.ApplySort(List);
            ColumnFit.Fit(List);
            _none.Visible = r.Bills.Count == 0;
            long total = r.Bills.Where(b => b.Status != "cancelled").Sum(b => b.NetCents);
            Summary.Text = r.Bills.Count == 200 ? "Showing the latest 200 bills. Narrow the dates to see the rest."
                : $"{r.Bills.Count} bill(s), Rs {Money.Format(total)} not counting cancelled";
        }

        private async Task<BillDetail> Load()
        {
            var row = List.Selected<BillRow>();
            if (row == null) { Ui.Error("Choose a bill first."); return null; }
            return await Api.Get<BillDetail>("bills/" + row.Id);
        }

        internal async Task Details()
        {
            var bill = await Load();
            if (bill == null) return;
            var sheet = BillActions.Describe(bill);
            if (Api.Is("cashier", "owner")) sheet.PrintText = "Print copy";       // who may reprint
            if (Ui.Details(sheet)) await PrintCopy(bill);
        }

        internal async Task CancelBill()
        {
            var bill = await Load();
            if (bill != null && await BillActions.Cancel(Api, bill)) await LoadData();
        }

        internal async Task Reprint()
        {
            var bill = await Load();
            if (bill != null) await PrintCopy(bill);
        }

        private async Task PrintCopy(BillDetail bill)
        {
            if (!Printing.TryPrint("Copy of " + bill.BillNo, Printing.Receipt(bill, copy: true))) return;   // nothing came out, so no reprint to record
            await Api.Post<object>($"bills/{bill.Id}/reprint", new { });
            Say($"Copy of {bill.BillNo} sent to the printer.");
        }
    }
}
