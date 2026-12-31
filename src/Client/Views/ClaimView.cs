using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>Insurance claim bills (US-44): find the bill, type the patient's details, print.</summary>
    public class ClaimView : View
    {
        public override string Title => "Claim bills";

        internal readonly TextBox BillNo, Member, Patient, Doctor, Search;
        internal readonly ComboBox Insurer;
        internal readonly ListView Lines, Claims;
        internal readonly Label Found, Note, ClaimsNote;
        private BillDetail _bill;
        private List<InsurerDto> _insurers = new List<InsurerDto>();

        public ClaimView(Api api) : base(api)
        {
            BillNo = Make.Box(160, () => Run(FindBill));
            Member = Make.Box(250);
            Patient = Make.Box(250);
            Doctor = Make.Box(250);
            Insurer = Make.Combo(250);
            Search = Make.Box(150, () => Run(LoadClaims));
            Lines = Make.Grid("Item:220", "Qty:50:r", "Price:80:r", "Amount:90:r");
            Claims = Make.Grid("Claim:80", "Date:60", "Invoice:80", "Insurer:100", "Patient:120", "Net Rs:70:r", "Copies:55:r");
            Found = new Label { Dock = DockStyle.Top, Height = 40, Font = Theme.Strong, ForeColor = Theme.Muted };
            Note = new Label { AutoSize = true, MaximumSize = new Size(270, 0), ForeColor = Theme.Muted, Margin = new Padding(6, 8, 0, 0) };
            ClaimsNote = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Theme.Muted };

            var form = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            form.Controls.Add(Make.Field("Insurer", Insurer));
            form.Controls.Add(Make.Field("Member / policy no", Member));
            form.Controls.Add(Make.Field("Patient name", Patient));
            form.Controls.Add(Make.Field("Doctor (optional)", Doctor));
            form.Controls.Add(Theme.KeyHint(Make.Button("Make claim and print", () => Run(MakeClaim), Theme.Accent), "F5"));
            if (api.Is("owner")) form.Controls.Add(Theme.KeyHint(Make.Button("Insurers...", () => Run(ManageInsurers)), "F8"));
            form.Controls.Add(Note);
            var left = new CardPanel { Dock = DockStyle.Left, Width = 310, Padding = new Padding(10) };
            left.Controls.Add(form);

            var bill = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            bill.Controls.Add(Lines);
            bill.Controls.Add(Found);
            var saved = new CardPanel { Dock = DockStyle.Bottom, Height = 220, Padding = new Padding(8) };
            saved.Controls.Add(Claims);
            saved.Controls.Add(Make.Row(DockStyle.Top, Search,
                Theme.KeyHint(Make.Button("Search", () => Run(LoadClaims)), "F3"), Theme.KeyHint(Make.Button("Reprint", () => Run(Reprint)), "Enter")));
            // the heading on its own line, so the search and its buttons stay together
            saved.Controls.Add(new Label { Text = "Saved claims", Dock = DockStyle.Top, Height = 28, Font = Theme.Heading });
            saved.Controls.Add(ClaimsNote);
            var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 0, 0) };
            right.Controls.Add(bill);
            right.Controls.Add(saved);

            Controls.Add(right);
            Controls.Add(left);
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Invoice no", BillNo), Theme.KeyHint(Make.Button("Find bill", () => Run(FindBill), Theme.Accent), "Enter")));
            Theme.KeepColumnsFitted(Lines);
            ColumnFit.Keep(Claims, 4, 110, "Copies", "Date", "Insurer");
            // the saved claims get their share of the height, however low the window
            SizeChanged += (s, e) => saved.Height = Math.Max(220, Height * 45 / 100);
            Claims.ItemActivate += (s, e) => Run(Reprint);
            ShowBill(null);
        }

        public override void Activated() => Run(LoadData);

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.F5) { Run(MakeClaim); return true; }
            return false;
        }

        internal async Task LoadData()
        {
            await LoadInsurers();
            await LoadClaims();
        }

        private async Task LoadInsurers()
        {
            _insurers = (await Api.Get<InsurerList>("insurers")).Insurers;
            var chosen = Insurer.SelectedItem as string;
            Insurer.Items.Clear();
            Insurer.Items.AddRange(_insurers.Where(i => i.Active).Select(i => (object)i.Name).ToArray());
            if (chosen != null && Insurer.Items.Contains(chosen)) Insurer.SelectedItem = chosen;
            else if (Insurer.Items.Count == 1) Insurer.SelectedIndex = 0;
            Note.Text = Insurer.Items.Count > 0 ? ""
                : Api.Is("owner") ? "No insurers yet. Press Insurers... and add them." : "No insurers yet. Ask the owner to add them.";
        }

        internal async Task LoadClaims()
        {
            var r = await Api.Get<ClaimList>("claims?q=" + Uri.EscapeDataString(Search.Text.Trim()));
            Claims.Items.Clear();
            foreach (var c in r.Claims)
                Claims.Add(c, c.ClaimNo, ShortDate(c.CreatedAt), c.BillNo, c.Insurer, c.PatientName, Money.Format(c.NetCents), c.PrintCount);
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
                       + (bill.Status == "cancelled" ? "  -  CANCELLED" : "");
        }

        internal async Task FindBill()
        {
            string number = BillNo.Text.Trim();
            if (number == "") { Ui.Error("Type the invoice number first."); return; }
            ShowBill(null);
            ShowBill(await Api.Get<BillDetail>("bills?bill_no=" + Uri.EscapeDataString(number)));
            Member.Focus();
        }

        internal async Task MakeClaim()
        {
            if (_bill == null) { Ui.Error("Find the bill first."); return; }
            var insurer = _insurers.FirstOrDefault(i => i.Name == Insurer.SelectedItem as string);
            if (insurer == null) { Ui.Error("Choose the insurer."); return; }
            if (Member.Text.Trim() == "") { Ui.Error("Enter the member or policy number."); return; }
            if (Patient.Text.Trim() == "") { Ui.Error("Enter the patient's name."); return; }
            var claim = await Api.Post<ClaimDto>("claims", new ClaimRequest
            {
                BillId = _bill.Id, InsurerId = insurer.Id, MemberNo = Member.Text, PatientName = Patient.Text, Doctor = Doctor.Text
            });
            // the patient's details are not left on the screen for the next customer
            BillNo.Text = Member.Text = Patient.Text = Doctor.Text = "";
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

        private async Task Send(int id)
        {
            var claim = await Api.Get<ClaimDto>("claims/" + id);
            if (claim.BillStatus == "cancelled") { Ui.Error("The bill of this claim was cancelled."); return; }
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

        /// <summary>Adds an insurer, or renames or switches off one in the list.</summary>
        internal async Task ManageInsurers()
        {
            await LoadInsurers();
            const string add = "(add a new insurer)";
            var pick = Ui.Ask("Insurers", new[] { Field.Choice("which", "Insurer", new[] { add }.Concat(_insurers.Select(i => i.Name)).ToArray()) });
            if (pick == null) return;
            var current = _insurers.FirstOrDefault(i => i.Name == pick["which"]);
            var v = Ui.Ask(current == null ? "New insurer" : "Change insurer", new[]
            {
                Field.Text("name", "Name", current?.Name), Field.Flag("active", "In use", current?.Active ?? true)
            });
            if (v == null) return;
            var dto = new InsurerDto { Name = v["name"], Active = v["active"] == "1" };
            if (current == null) await Api.Post<object>("insurers", dto);
            else await Api.Put<object>("insurers/" + current.Id, dto);
            await LoadInsurers();
            Say("Insurer saved.");
        }
    }
}
