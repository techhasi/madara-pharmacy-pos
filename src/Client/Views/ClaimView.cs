using System;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Insurance claim bills (US-44): find the bill, type the patient's details, print.</summary>
    public class ClaimView : View
    {
        public override string Title => "Claim bills";

        internal readonly TextBox BillNo, Patient, Age, Doctor, Search;
        internal readonly ListView Lines, Claims;
        internal readonly Label Found, ClaimsNote;
        private BillDetail _bill;

        public ClaimView(Api api) : base(api)
        {
            BillNo = Make.Box(160, () => Run(FindBill));
            Patient = Make.Box(250);
            Age = Make.Box(80);
            Doctor = Make.Box(250);
            Search = Make.Box(150, () => Run(LoadClaims));
            Lines = Make.Grid("Item:220", "Qty:50:r", "Price:80:r", "Amount:90:r");
            Claims = Make.Grid("Claim:80", "Date:60", "Invoice:80", "Doctor:100", "Patient:120", "Net Rs:70:r", "Copies:55:r");
            Found = new Label { Dock = DockStyle.Top, Height = 40, Font = Theme.Strong, ForeColor = Theme.Muted };
            ClaimsNote = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Theme.Muted };

            var form = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            form.Controls.Add(Make.Field("Patient name", Patient));
            form.Controls.Add(Make.Field("Patient age (years)", Age, 150));
            form.Controls.Add(Make.Field("Doctor", Doctor));
            form.Controls.Add(Theme.KeyHint(Make.Button("Make claim and print", () => Run(MakeClaim), Theme.Accent), "F5"));
            var left = new CardPanel { Dock = DockStyle.Left, Width = 310, Padding = new Padding(10) };
            left.Controls.Add(form);

            var bill = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            bill.Controls.Add(Lines);
            bill.Controls.Add(Found);
            var saved = new CardPanel { Dock = DockStyle.Bottom, Height = 270, Padding = new Padding(8) };
            saved.Controls.Add(Claims);
            saved.Controls.Add(Make.Row(DockStyle.Top, Search,
                Theme.KeyHint(Make.Button("Search", () => Run(LoadClaims)), "F3"), Theme.KeyHint(Make.Button("Reprint", () => Run(Reprint)), "Enter")));
            // the heading on its own line, so the search and its buttons stay together
            var heading = new Label { Text = "Saved claims", AutoSize = true, Font = Theme.Heading, Margin = new Padding(3, 10, 16, 3) };
            var title = Make.Row(DockStyle.Top, heading);
            if (api.Is("owner")) title.Controls.Add(Theme.KeyHint(Make.Button("Delete", () => Run(Delete), Color.Firebrick), "Del"));
            saved.Controls.Add(title);
            saved.Controls.Add(ClaimsNote);
            var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 0, 0) };
            right.Controls.Add(bill);
            right.Controls.Add(saved);

            Controls.Add(right);
            Controls.Add(left);
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Invoice no", BillNo), Theme.KeyHint(Make.Button("Find bill", () => Run(FindBill), Theme.Accent), "Enter")));
            Theme.KeepColumnsFitted(Lines);
            ColumnFit.Keep(Claims, 4, 110, "Copies", "Date", "Doctor");
            // the saved claims get their share of the height, however low the window
            SizeChanged += (s, e) => saved.Height = Math.Max(270, Height * 45 / 100);
            Claims.ItemActivate += (s, e) => Run(Reprint);
            ShowBill(null);
        }

        public override void Activated() => Run(LoadData);

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.F5) { Run(MakeClaim); return true; }
            if (key == Keys.Delete && Claims.Focused && Api.Is("owner")) { Run(Delete); return true; }
            return false;
        }

        internal Task LoadData() => LoadClaims();

        internal async Task LoadClaims()
        {
            var r = await Api.Get<ClaimList>("claims?q=" + Uri.EscapeDataString(Search.Text.Trim()));
            Claims.Items.Clear();
            foreach (var c in r.Claims)
                Claims.Add(c, c.ClaimNo, ShortDate(c.CreatedAt), c.BillNo, c.Doctor, c.PatientName, Money.Format(c.NetCents), c.PrintCount);
            Theme.ApplySort(Claims);
            ColumnFit.Fit(Claims);
            ClaimsNote.Text = r.Claims.Count > 0 ? "" : Search.Text.Trim() == "" ? "No claim bills made yet." : "No claim matches that number.";
        }

        private static string ShortDate(string utc)
        {
            string local = Fmt.Time(utc);
            return local.Length == 16 ? local.Substring(5, 5) : local;
        }

        private void ShowBill(BillDetail bill)
        {
            _bill = bill;
            Lines.Items.Clear();
            if (bill == null)
            {
                Found.Text = "Type the invoice number printed on the receipt and press Enter.";
                return;
            }
            foreach (var l in bill.Lines) Lines.Add(l, l.Name, l.Qty, Money.Format(l.UnitPriceCents), Money.Format(l.LineTotalCents));
            Theme.ApplySort(Lines);
            Theme.FitColumns(Lines);
            Found.Text = $"{bill.BillNo}  {Fmt.Time(bill.PaidAt)}  -  Net Rs {Money.Format(bill.NetCents)}"
                       + (bill.DiscountCents > 0 ? $" (discount {Money.Format(bill.DiscountCents)})" : "")
                       + (bill.Status == "cancelled" ? "  -  CANCELLED" : bill.FullyReturned ? "  -  ALL RETURNED, no claim can be made" : "");
        }

        internal async Task FindBill()
        {
            string number = BillNo.Text.Trim();
            if (number == "") { Ui.Error("Type the invoice number first."); return; }
            ShowBill(null);
            ShowBill(await Api.Get<BillDetail>("bills?bill_no=" + Uri.EscapeDataString(number)));
            Patient.Focus();
        }

        internal async Task MakeClaim()
        {
            if (_bill == null) { Ui.Error("Find the bill first."); return; }
            if (_bill.FullyReturned) { Ui.Error("Everything on this bill was returned. No claim bill can be made for it."); return; }
            if (Patient.Text.Trim() == "") { Ui.Error("Enter the patient's name."); return; }
            if (!int.TryParse(Age.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int age) || age > 130)
            {
                Ui.Error("Enter the patient's age in whole years, 0 to 130.");
                return;
            }
            if (Doctor.Text.Trim() == "") { Ui.Error("Enter the doctor's name."); return; }
            var claim = await Api.Post<ClaimDto>("claims", new ClaimRequest
            {
                BillId = _bill.Id, PatientName = Patient.Text, PatientAge = age, Doctor = Doctor.Text
            });
            // the patient's details are not left on the screen for the next customer
            BillNo.Text = Patient.Text = Age.Text = Doctor.Text = "";
            ShowBill(null);
            await Send(claim.Id);
            await LoadClaims();
        }

        internal async Task Reprint()
        {
            var claim = Claims.Selected<ClaimDto>();
            if (claim == null) { Ui.Error("Choose a claim in the list first."); return; }
            await Send(claim.Id);
            await LoadClaims();
        }

        internal async Task Delete()
        {
            var claim = Claims.Selected<ClaimDto>();
            if (claim == null) { Ui.Error("Choose a claim in the list first."); return; }
            var v = Ui.Ask("Delete claim " + claim.ClaimNo, new[] { Field.Text("reason", "Reason (no patient details)") });
            if (v == null) return;
            string reason = v["reason"].Trim();
            if (reason == "") { Ui.Error("Type why this claim bill is being deleted."); return; }
            if (!Ui.ConfirmDestructive($"Delete claim {claim.ClaimNo} of invoice {claim.BillNo}? It is erased, with the patient details. The sale is not changed.")) return;
            await Api.Post<JObject>($"claims/{claim.Id}/delete", new CancelRequest { Reason = reason });
            await LoadClaims();
            Say($"Claim {claim.ClaimNo} deleted.");
        }

        private async Task Send(int id)
        {
            var claim = await Api.Get<ClaimDto>("claims/" + id);
            if (claim.BillStatus == "cancelled") { Ui.Error("The bill of this claim was cancelled."); return; }
            if (claim.FullyReturned && claim.PrintCount == 0) { Ui.Error("Everything on this bill was returned. A claim never printed cannot be printed now."); return; }
            claim.Copy = claim.PrintCount > 0;
            // counted only once the job has gone: a cancelled or failed print must not turn the first page into a copy
            if (!ClaimPrint.Print("Claim " + claim.ClaimNo, claim))
            {
                Say($"Claim {claim.ClaimNo} is saved but not printed. Pick it under Saved claims and press Reprint.");
                return;
            }
            await Api.Post<ClaimDto>($"claims/{id}/print", new { });
            Say($"Claim {claim.ClaimNo}{(claim.Copy ? " (copy)" : "")} sent to print.");
        }
    }
}
