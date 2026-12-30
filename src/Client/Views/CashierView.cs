using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Scan a slip, discount, take payment, save the bill (US-04), and run the shift (US-08).</summary>
    public class CashierView : View
    {
        public override string Title => "Cashier";

        private static readonly string[] OtherMethods = { "card", "lankaQR", "transfer", "wallet", "voucher", "cheque", "credit" };

        internal readonly TextBox SlipNo, DiscountValue, DiscountReason, Cash, Other, CardLast4, Reference;
        internal readonly ComboBox DiscountType, Method;
        internal readonly ListView Lines;
        internal readonly Label Totals, Change, Shift;
        internal SlipResponse Slip;
        internal int? ShiftId;

        public CashierView(Api api) : base(api)
        {
            SlipNo = Make.Box(160, () => Run(LoadSlip));
            Lines = Make.Grid("Name:200", "Batch:70", "Expiry:115", "Qty:45:r", "Unit:70:r", "Amount:90:r");
            DiscountType = Make.Combo(90);
            DiscountType.Items.AddRange(new object[] { "none", "percent", "rupees" });
            DiscountType.SelectedIndex = 0;
            DiscountValue = Make.Box(70);
            DiscountReason = Make.Box(200);
            Totals = Make.Label("", bold: true);
            Cash = Make.Box(100, () => Run(Pay));
            Other = Make.Box(100, () => Run(Pay));
            Method = Make.Combo(90);
            Method.Items.AddRange(OtherMethods);
            Method.SelectedIndex = 0;
            CardLast4 = Make.Box(50);
            CardLast4.MaxLength = 4;           // never the full card number
            Reference = Make.Box(110);
            Change = Make.Label("", bold: true);
            Shift = Make.Label("Checking shift...");

            var pay = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true };
            pay.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pay.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            void Wide(Control c)
            {
                c.Dock = DockStyle.Top;
                pay.Controls.Add(c);
                pay.SetColumnSpan(c, 2);
            }
            void Pair(string label, Control input)
            {
                input.Dock = DockStyle.Top;
                var caption = Make.Label(label);
                caption.Margin = new Padding(4, 7, 2, 0);
                input.Margin = new Padding(4, 3, 4, 2);
                pay.Controls.Add(caption);
                pay.Controls.Add(input);
            }

            Wide(Make.Label("To pay"));
            Totals.AutoSize = false;
            Totals.Height = 62;
            Totals.TextAlign = ContentAlignment.MiddleLeft;
            Wide(Totals);
            Pair("Discount", DiscountType);
            Pair("Value", DiscountValue);
            Pair("Reason", DiscountReason);
            Pair("Cash Rs", Cash);
            Pair("Other", Method);
            Pair("Amount", Other);
            Pair("Card last 4", CardLast4);
            Pair("Reference", Reference);
            Change.AutoSize = false;
            Change.Dock = DockStyle.Top;
            Change.Height = 34;
            Change.TextAlign = ContentAlignment.MiddleLeft;
            var footer = new Panel { Dock = DockStyle.Bottom, Height = 86 };
            var save = Make.Button("Save bill   F5", () => Run(Pay), Color.DarkGreen);
            save.MinimumSize = new Size(0, 46);
            save.Dock = DockStyle.Bottom;
            footer.Controls.Add(Change);
            footer.Controls.Add(save);

            var side = new CardPanel { Dock = DockStyle.Right, Width = 320, Padding = new Padding(12, 6, 12, 8) };
            side.Controls.Add(pay);
            side.Controls.Add(footer);
            var main = new Panel { Dock = DockStyle.Fill };
            main.Controls.Add(Make.Fill(Lines));
            main.Controls.Add(Make.Row(DockStyle.Top, Make.Label("Slip no / barcode"), SlipNo,
                Make.Button("Load", () => Run(LoadSlip), Color.SteelBlue)));

            Controls.Add(main);
            Controls.Add(new Panel { Dock = DockStyle.Right, Width = 12 });
            Controls.Add(side);
            Controls.Add(Make.Row(DockStyle.Top, Shift, Make.Button("Open shift", () => Run(OpenShift)),
                Make.Button("Cash in / out", () => Run(CashMovement)), Make.Button("Shift summary", () => Run(Summary)),
                Make.Button("Close shift", () => Run(CloseShift))));

            foreach (var box in new[] { DiscountValue, Cash, Other }) box.TextChanged += (s, e) => Recalculate();
            DiscountType.SelectedIndexChanged += (s, e) => Recalculate();
            Recalculate();
        }

        public override void Activated()
        {
            SlipNo.Focus();
            Run(RefreshShift);
        }

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.F5) Run(Pay);
            else if (key == Keys.Escape) Clear();
            else return false;
            return true;
        }

        // ── shift ────────────────────────────────────────────────────────────
        internal async Task RefreshShift()
        {
            var shift = await Api.Get<JObject>("shifts/current");
            ShiftId = (int?)shift["id"];
            Shift.Text = ShiftId == null ? "No shift open"
                : $"Shift open since {Fmt.Time((string)shift["opened_at"])}, float Rs {Money.Format((long)shift["opening_cash_cents"])}";
            Shift.ForeColor = ShiftId == null ? Theme.Danger : Theme.Muted;
        }

        internal async Task OpenShift()
        {
            var v = Ui.Ask("Open shift", new[] { Field.Text("float", "Cash in drawer (Rs)") });
            if (v == null) return;
            if (!Money.TryParse(v["float"], out long cents)) { Ui.Error("Enter the amount, for example 5000 or 5000.50."); return; }
            await Api.Post<JObject>("shifts/open", new OpenShiftRequest { OpeningCashCents = cents });
            await RefreshShift();
        }

        internal async Task CashMovement()
        {
            if (ShiftId == null) { Ui.Error("Open a shift first."); return; }
            var v = Ui.Ask("Cash in / out", new[]
            {
                Field.Choice("type", "Type", new[] { "paid_in", "paid_out", "petty", "expense" }),
                Field.Text("amount", "Amount (Rs)"), Field.Text("reason", "Reason")
            });
            if (v == null) return;
            if (!Money.TryParse(v["amount"], out long cents) || cents == 0 || v["reason"].Trim() == "")
            {
                Ui.Error("Enter an amount above zero and a reason.");
                return;
            }
            await Api.Post<JObject>($"shifts/{ShiftId}/cash-movements",
                new CashMovementRequest { Type = v["type"], AmountCents = cents, Reason = v["reason"] });
            Say($"Recorded {v["type"]} Rs {Money.Format(cents)}");
        }

        internal async Task Summary()
        {
            if (ShiftId == null) { Ui.Error("No shift open."); return; }
            var s = await Api.Get<JObject>("reports/cashier-summary?shift_id=" + ShiftId);
            Ui.Info($"Bills: {s["bills_count"]}\nNet sales: Rs {Money.Format((long)s["net_cents"])}\n" +
                    $"Cash taken: Rs {Money.Format((long)s["cash_in_cents"])}\nCard: Rs {Money.Format((long)s["card_in_cents"])}");
        }

        internal async Task CloseShift()
        {
            if (ShiftId == null) { Ui.Error("No shift open."); return; }
            var v = Ui.Ask("Close shift", new[] { Field.Text("counted", "Cash counted (Rs)"), Field.Text("notes", "Notes") });
            if (v == null) return;
            if (!Money.TryParse(v["counted"], out long cents)) { Ui.Error("Enter the counted amount."); return; }
            var r = await Api.Post<JObject>($"shifts/{ShiftId}/close", new CloseShiftRequest { CountedCashCents = cents, Notes = v["notes"] });
            long variance = (long)r["variance_cents"];
            Ui.Info($"Shift closed.\nExpected: Rs {Money.Format((long)r["expected_cash_cents"])}\n" +
                    $"Counted: Rs {Money.Format(cents)}\nVariance: Rs {Money.Format(variance)}");
            await RefreshShift();
        }

        // ── slip and payment ─────────────────────────────────────────────────
        internal async Task LoadSlip()
        {
            string no = SlipNo.Text.Trim();
            if (no.Length == 0) return;
            Clear();
            var list = await Api.Get<JObject>("slips?slip_no=" + Uri.EscapeDataString(no));
            var found = ((JArray)list["slips"]).FirstOrDefault();
            if (found == null) { Ui.Error($"Slip {no} was not found."); return; }
            if ((string)found["status"] != "open") { Ui.Error($"Slip {no} is {found["status"]}. It cannot be paid."); return; }

            Slip = await Api.Get<SlipResponse>("slips/" + found["id"]);
            SlipNo.Text = Slip.SlipNo;
            foreach (var l in Slip.Lines)
            {
                var row = Lines.Add(l, l.Name, l.BatchNo, l.ExpiryDate, l.Qty, Money.Format(l.UnitPriceCents), Money.Format(l.Qty * l.UnitPriceCents));
                row.ForeColor = Fmt.ExpiryColor(l.ExpiryDate);
            }
            Recalculate();
            Cash.Focus();
            Say($"Slip {Slip.SlipNo} loaded.");
        }

        private long Gross => Slip?.Lines.Sum(l => l.Qty * l.UnitPriceCents) ?? 0;

        /// <summary>Discount as the service wants it: basis points for percent, cents for rupees.</summary>
        private bool TryDiscount(out string type, out int value, out long amount)
        {
            type = null; value = 0; amount = 0;
            if (DiscountType.SelectedIndex == 0) return true;
            // two decimals read the same way for percent (to basis points) and rupees (to cents)
            if (!Money.TryParse(DiscountValue.Text, out long parsed)) return DiscountValue.Text.Trim() == "";
            bool percent = DiscountType.SelectedIndex == 1;
            if (percent ? parsed > 10000 : parsed > Gross || parsed > int.MaxValue) return false;
            type = percent ? "percent" : "fixed";
            value = (int)parsed;
            amount = percent ? Gross * value / 10000 : value;
            return true;
        }

        private void Recalculate()
        {
            bool discountOk = TryDiscount(out _, out _, out long discount);
            long net = Gross - discount;
            Totals.Text = discountOk ? "Rs " + Money.Format(net) + (discount > 0 ? $"\nafter {Money.Format(discount)} off {Money.Format(Gross)}" : "") : "Check the discount";
            Totals.Font = discount > 0 || !discountOk ? Theme.Heading : Theme.Figure;

            Money.TryParse(Cash.Text, out long cash);
            Money.TryParse(Other.Text, out long other);
            long balance = cash + other - net;
            Change.Text = Slip == null ? "" : balance >= 0 ? "Change Rs " + Money.Format(balance) : "Still due Rs " + Money.Format(-balance);
            Change.ForeColor = balance >= 0 ? Theme.Good : Theme.Danger;
        }

        internal async Task Pay()
        {
            if (Slip == null) { Ui.Error("Load a slip first."); return; }
            if (!TryDiscount(out var type, out int value, out _)) { Ui.Error("Check the discount."); return; }

            var payments = new List<PaymentRequest>();
            foreach (var (box, method) in new[] { (Cash, "cash"), (Other, (string)Method.SelectedItem) })
            {
                if (box.Text.Trim() == "") continue;
                if (!Money.TryParse(box.Text, out long cents)) { Ui.Error("Check the payment amount: " + box.Text); return; }
                if (cents == 0) continue;
                var payment = new PaymentRequest { Method = method, AmountCents = cents };
                if (method != "cash")
                {
                    if (CardLast4.Text.Trim() != "") payment.CardLast4 = CardLast4.Text.Trim();
                    if (Reference.Text.Trim() != "") payment.Reference = Reference.Text.Trim();
                }
                payments.Add(payment);
            }
            if (payments.Count == 0) { Ui.Error("Enter the payment."); return; }
            if (ShiftId == null && !Ui.Confirm("No shift is open, so this cash will not be counted in any shift. Continue?")) return;

            var request = new CreateBillRequest
            {
                SlipId = Slip.Id, Type = "retail", DiscountType = type, DiscountValue = value,
                DiscountReason = DiscountReason.Text.Trim(), Payments = payments
            };
            BillResponse bill;
            try { bill = await Api.Post<BillResponse>("bills", request); }
            catch (ApiException ex) when (ex.Code == "discount_override_required")
            {
                var v = Ui.Ask(ex.Message, new[] { Field.Text("user", "Owner username"), Field.Password("pin", "Owner PIN") });
                if (v == null) return;
                request.OverrideUsername = v["user"];
                request.OverridePin = v["pin"];
                try { bill = await Api.Post<BillResponse>("bills", request); }
                catch (ApiException bad) when (bad.Status == 401) { Ui.Error("The owner username or PIN is wrong."); return; }
            }

            Clear();
            SlipNo.Clear();
            SlipNo.Focus();
            Say($"Bill {bill.BillNo} saved. Change Rs {Money.Format(bill.ChangeCents)}");
            try { Printing.Print("Receipt " + bill.BillNo, Printing.Receipt(await Api.Get<BillDetail>("bills/" + bill.Id))); }
            catch (ApiException ex) { Ui.Error($"Bill {bill.BillNo} is saved but the receipt could not be loaded: {ex.Message}"); }
            Ui.Info($"Bill {bill.BillNo} saved.\nChange: Rs {Money.Format(bill.ChangeCents)}");
        }

        private void Clear()
        {
            Slip = null;
            Lines.Items.Clear();
            DiscountType.SelectedIndex = 0;
            foreach (var box in new[] { DiscountValue, DiscountReason, Cash, Other, CardLast4, Reference }) box.Clear();
            Recalculate();
        }
    }
}
