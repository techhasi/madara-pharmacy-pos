using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Scan a paid bill, check the medicines, dispense (US-05). Never shows cost.</summary>
    public class DispenseView : View
    {
        public override string Title => "Dispense";

        internal readonly TextBox BillNo;
        internal readonly ListView Lines;
        internal readonly Label Info;
        internal readonly Button DispenseButton, LabelButton;
        internal BillDetail Bill;
        private readonly Label _none = EmptyNote.Make("Scan the receipt or type the bill number, then press Enter.");

        public DispenseView(Api api) : base(api)
        {
            BillNo = Make.Box(180, () => Run(LoadBill));
            Info = Make.Label("", bold: true);
            Lines = Make.Grid("Name:320", "Batch:140", "Expiry:120", "Qty:80:r");
            DispenseButton = Theme.KeyHint(Make.Button("Dispense", () => Run(Dispense), Color.DarkGreen), "F5");
            DispenseButton.Enabled = false;
            LabelButton = Make.Button("Label", () => Run(PrintLabel));
            LabelButton.Enabled = false;
            Lines.SelectedIndexChanged += (s, e) => LabelButton.Enabled = Lines.SelectedItems.Count > 0;

            Lines.Controls.Add(_none);
            Controls.Add(Make.Fill(Lines));
            Controls.Add(Make.Row(DockStyle.Top, Info));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Bill no / barcode", BillNo, 240), Theme.KeyHint(Make.Button("Load", () => Run(LoadBill), Color.SteelBlue), "Enter")));
            Controls.Add(Make.Row(DockStyle.Bottom, DispenseButton, LabelButton));
        }

        public override void Activated() => BillNo.Focus();

        public override bool HandleKey(Keys key)
        {
            if (key != Keys.F5) return false;
            Run(Dispense);
            return true;
        }

        internal async Task LoadBill()
        {
            string no = BillNo.Text.Trim();
            if (no.Length == 0) return;
            Show(null);
            Show(await Api.Get<BillDetail>("bills?bill_no=" + Uri.EscapeDataString(no)));
            BillNo.SelectAll();
        }

        private void Show(BillDetail bill)
        {
            Bill = bill;
            Lines.Items.Clear();
            LabelButton.Enabled = false;
            Info.Text = "";
            _none.Visible = bill == null;
            DispenseButton.Visible = bill?.ReturnedInFull != true;       // nothing left to hand out
            DispenseButton.Enabled = bill?.Status == "paid" && !bill.ReturnedInFull;
            if (bill == null) return;

            Info.Text = $"{bill.BillNo}  -  {bill.Status.ToUpperInvariant()}{(bill.ReturnedInFull ? ", ALL RETURNED" : "")}  -  Rs {Money.Format(bill.NetCents)}  -  paid {Fmt.Time(bill.PaidAt)}";
            Info.ForeColor = DispenseButton.Enabled ? Theme.Good : Theme.Danger;
            foreach (var l in bill.Lines)
                Lines.Add(l, l.Name, l.BatchNo, l.ExpiryDate, l.Qty).ForeColor = Fmt.ExpiryColor(l.ExpiryDate);
            Theme.ApplySort(Lines);
        }

        /// <summary>A dosage label for the selected medicine on the bill.</summary>
        internal async Task PrintLabel()
        {
            var line = Lines.Selected<BillLineDto>();
            if (line != null) await LabelDialog.Open(Api, line.Name, Bill.BillNo, line.ItemId, line.Id);
        }

        internal async Task Dispense()
        {
            if (Bill?.Status != "paid" || Bill.ReturnedInFull) return;
            if (!Ui.ConfirmDestructive($"Dispense {Bill.BillNo}?")) return;
            await Api.Post<JObject>($"bills/{Bill.Id}/dispense", new { });
            Say($"{Bill.BillNo} dispensed.");
            Show(null);
            BillNo.Clear();
            BillNo.Focus();
        }
    }
}
