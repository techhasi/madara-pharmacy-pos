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
    /// <summary>The pop-up that adds or edits a customer. Consent is asked, never assumed.</summary>
    internal static class CustomerForm
    {
        public static bool MayRecord(Api api) => api.Is("assistant", "cashier", "pharmacist", "owner");

        /// <summary>The saved customer, or null when cancelled or something is missing.</summary>
        public static async Task<CustomerDto> Edit(Api api, CustomerDto existing, string typed = "")
        {
            bool digits = typed.Length > 0 && typed.All(c => char.IsDigit(c) || "+ ()-".IndexOf(c) >= 0);
            var v = Ui.Ask(existing == null ? "New customer" : "Edit customer", new[]
            {
                Field.Text("name", "Name", existing?.Name ?? (digits ? "" : typed)),
                Field.Text("phone", "Telephone", existing?.Phone ?? (digits ? typed : "")),
                Field.Text("dob", "Date of birth (yyyy-MM-dd)", existing?.Dob),
                Field.Text("address", "Address", existing?.Address),
                Field.Flag("history", "Agrees: keep my purchase history", existing?.ConsentHistory == true),
                Field.Flag("refill", "Agrees: remind me to refill", existing?.ConsentRefill == true),
                Field.Flag("promo", "Agrees: send me offers", existing?.ConsentPromo == true)
            });
            if (v == null) return null;
            if (v["name"].Trim() == "") { Ui.Error("Enter the customer's name."); return null; }
            var request = new CustomerRequest
            {
                Name = v["name"], Phone = v["phone"], Dob = v["dob"], Address = v["address"],
                ConsentHistory = v["history"] == "1", ConsentRefill = v["refill"] == "1", ConsentPromo = v["promo"] == "1"
            };
            if (existing == null && v["history"] + v["refill"] + v["promo"] == "") { Ui.Error("Ask the customer and tick what they agree to."); return null; }
            if (existing != null) return await api.Put<CustomerDto>("customers/" + existing.Id, request);
            var made = await api.Post<CustomerDto>("customers", request);
            if (made.Restored) Ui.Info(BroughtBack(made));
            return made;
        }

        private static string BroughtBack(CustomerDto c)
        {
            var kept = new List<string> { "past bills" };
            if (!string.IsNullOrEmpty(c.Dob)) kept.Add("date of birth");
            if (!string.IsNullOrEmpty(c.Address)) kept.Add("address");
            if (c.Tier != "standard") kept.Add("tier " + c.Tier);
            if (c.Points > 0) kept.Add(c.Points + " points");
            if (c.CreditLimitCents > 0) kept.Add("pay later limit Rs " + Money.Format(c.CreditLimitCents));
            return $"An earlier record of {c.Name} was brought back.\nKept: {string.Join(", ", kept)}.\n" +
                   "Pay later is switched OFF. The owner can switch it on in Owner settings.";
        }
    }

    /// <summary>The customer box on the Sale and Cashier screens: a phone number or part of a name, then Enter.</summary>
    internal class CustomerPicker
    {
        private const string Caption = "Customer  Ctrl+U";
        private readonly Api _api;
        private readonly Label _caption;
        private bool _setting;

        public readonly TextBox Box;
        public readonly FieldPanel Panel;
        /// <summary>Points and pay later figures, for a screen that has room for them.</summary>
        public readonly Label Info = new Label { AutoSize = false, Height = 36, Font = Theme.Small, ForeColor = Theme.Muted, UseMnemonic = false, AutoEllipsis = true };
        public CustomerDto Chosen { get; private set; }
        public event Action Changed;

        public CustomerPicker(Api api, Action<Func<Task>> run, int width)
        {
            _api = api;
            Box = Make.Box(width - 20, () => run(Find));
            Panel = Make.Field(Caption, Box, width);
            _caption = Panel.Controls.OfType<Label>().First();
            // other words in the box are no longer the chosen customer
            Box.TextChanged += (s, e) => { if (!_setting && Chosen != null) Choose(null); };
        }

        public void Focus()
        {
            Box.Focus();
            Box.SelectAll();
        }

        /// <summary>Puts a customer (or nobody) in the box.</summary>
        public void Set(CustomerDto customer)
        {
            _setting = true;
            Box.Text = customer?.Name ?? "";
            _setting = false;
            Choose(customer);
        }

        private void Choose(CustomerDto c)
        {
            Chosen = c;
            bool preferred = c?.Tier == "preferred";
            _caption.Text = preferred ? "Preferred - usual discount 5%" : Caption;
            _caption.ForeColor = preferred ? Theme.AccentDark : Theme.Muted;
            var parts = new List<string>();
            if (c != null)
            {
                if (c.CreditAllowed) parts.Add($"Owes Rs {Money.Format(c.BalanceCents)} of {Money.Format(c.CreditLimitCents)}");
                if (c.PointValueCents > 0) parts.Add($"{c.Points} points");
                if (preferred) parts.Add("Preferred - usual discount 5%");
            }
            Info.Text = string.Join("\n", parts);
            Changed?.Invoke();
        }

        /// <summary>False, with a message, when something is typed that names no chosen customer.</summary>
        public bool Resolved()
        {
            if (Chosen != null || Box.Text.Trim() == "") return true;
            Ui.Error("Press Enter in the customer box to find the customer, or clear it.");
            return false;
        }

        public async Task Find()
        {
            string q = Box.Text.Trim();
            if (q == "") { Set(null); return; }
            var found = await _api.Get<CustomerListResponse>("customers/search?limit=50&q=" + Uri.EscapeDataString(q));
            CustomerDto pick;
            if (found.Total == 0)
            {
                if (!CustomerForm.MayRecord(_api)) { Ui.Info($"No customer found for \"{q}\"."); return; }
                if (!Ui.Confirm($"No customer found for \"{q}\".\nAdd a new customer?")) return;
                pick = await CustomerForm.Edit(_api, null, q);
                if (pick == null) return;
            }
            else if (found.Total == 1) pick = found.Customers[0];
            else
            {
                var labels = found.Customers.Select(c => $"{c.Name}  |  {c.Phone}  |  #{c.Id}").ToArray();
                string title = found.Total > labels.Length ? $"{found.Total} found - type more to narrow" : "Which customer?";
                var v = Ui.Ask(title, new[] { Field.Choice("customer", "Customer", labels) });
                if (v == null) return;
                pick = found.Customers[Math.Max(0, Array.IndexOf(labels, v["customer"]))];
            }
            if (!pick.ConsentHistory)
            {
                Set(null);
                Ui.Error($"{pick.Name} has not agreed to a purchase history, so cannot be put on a bill.");
                return;
            }
            Set(pick);
        }
    }

    /// <summary>Customers with their consent, and what each has bought (US-20, US-22).</summary>
    public class CustomersView : View
    {
        public override string Title => "Customers";

        internal readonly TextBox Search;
        internal readonly ListView Customers, History;
        internal readonly Label Count, Bought;
        private int _historyOf, _historyTotal;

        public CustomersView(Api api) : base(api)
        {
            Search = Make.Box(220, () => Run(LoadData));
            Customers = Make.Grid("Name:180", "Phone:105", "Agrees to:145", "Tier:90", "Pay later:80", "Owes:80:r", "Points:65:r");
            History = Make.Grid("Date:150", "Bill no:90", "Items:340", "Qty:50:r", "Net:80:r");
            ColumnFit.Keep(Customers, 0, 180, "Points", "Tier", "Agrees to");      // the pay later limit is never cut
            Count = Make.Label("");
            Bought = Make.Label("Select a customer and press History.");

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 10 };
            split.Panel1.Controls.Add(Make.Fill(Customers));
            split.Panel2.Controls.Add(Make.Fill(History));
            var bar = Make.Row(DockStyle.Top, Make.Field("Phone or name", Search),
                Theme.KeyHint(Make.Button("Find", () => Run(LoadData)), "Enter"));
            if (CustomerForm.MayRecord(api))
            {
                bar.Controls.Add(Theme.KeyHint(Make.Button("New", () => Run(New), Color.ForestGreen), "F2"));
                bar.Controls.Add(Theme.KeyHint(Make.Button("Edit", () => Run(Edit)), "F4"));
            }
            if (api.Is("cashier", "pharmacist", "owner")) bar.Controls.Add(Theme.KeyHint(Make.Button("History", () => Run(() => LoadHistory(false))), "F5"));
            if (api.Is("owner"))
            {
                bar.Controls.Add(Theme.KeyHint(Make.Button("Owner settings", () => Run(OwnerSettings)), "F6"));
                bar.Controls.Add(Theme.KeyHint(Make.Button("Remove data", () => Run(Anonymise), Color.Firebrick), "Del"));
                bar.Controls.Add(Theme.KeyHint(Make.Button("Remove customer", () => Run(Remove), Color.Firebrick), "F8"));
            }
            bar.Controls.Add(Count);
            var more = Make.Row(DockStyle.Bottom, Bought);
            if (api.Is("cashier", "pharmacist", "owner")) more.Controls.Add(Theme.KeyHint(Make.Button("Older bills", () => Run(() => LoadHistory(true))), "F7"));

            Controls.Add(split);
            Controls.Add(bar);
            Controls.Add(more);
            Customers.ItemActivate += (s, e) => Run(Edit);
        }

        public override void Activated()
        {
            Search.Focus();
            Run(LoadData);
        }

        public override bool HandleKey(Keys key)
        {
            bool money = Api.Is("cashier", "pharmacist", "owner");
            if (key == Keys.F2 && CustomerForm.MayRecord(Api)) Run(New);
            else if (key == Keys.F4 && CustomerForm.MayRecord(Api)) Run(Edit);
            else if (key == Keys.F5 && money) Run(() => LoadHistory(false));
            else if (key == Keys.F6 && Api.Is("owner")) Run(OwnerSettings);
            else if (key == Keys.F7 && money) Run(() => LoadHistory(true));
            else if (key == Keys.Delete && Customers.Focused && Api.Is("owner")) Run(Anonymise);
            else if (key == Keys.F8 && Api.Is("owner")) Run(Remove);
            else return false;
            return true;
        }

        internal async Task LoadData()
        {
            var found = await Api.Get<CustomerListResponse>("customers/search?all=true&q=" + Uri.EscapeDataString(Search.Text.Trim()));
            var selected = Customers.Selected<CustomerDto>()?.Id;
            Customers.Items.Clear();
            bool money = Api.Is("cashier", "pharmacist", "owner");
            foreach (var c in found.Customers)
            {
                string agrees = string.Join(", ", new[] { (c.ConsentHistory, "history"), (c.ConsentRefill, "refills"), (c.ConsentPromo, "offers") }
                    .Where(x => x.Item1).Select(x => x.Item2));
                var row = Customers.Add(c, c.Name, c.Phone, c.Anonymised ? "removed" : agrees, c.Tier,
                    !money ? "" : c.CreditAllowed ? Money.Format(c.CreditLimitCents) : "no",
                    money ? Money.Format(c.BalanceCents) : "", money ? c.Points.ToString() : "");
                if (!c.Active) row.ForeColor = Theme.Muted;
                if (c.Id == selected) row.Selected = true;
            }
            Theme.ApplySort(Customers);
            ColumnFit.Fit(Customers);
            Count.Text = found.Total == 0 ? (Search.Text.Trim() == "" ? "No customers yet. Press F2 to add one." : "Nobody matches.")
                : found.Total > found.Customers.Count ? $"{found.Customers.Count} of {found.Total} shown - type more to narrow"
                : found.Total == 1 ? "1 customer" : $"{found.Total} customers";
        }

        internal void Pick(int id)
        {
            foreach (ListViewItem row in Customers.Items) row.Selected = ((CustomerDto)row.Tag).Id == id;
        }

        private CustomerDto Selected()
        {
            var c = Customers.Selected<CustomerDto>();
            if (c == null) Ui.Error("Select a customer in the list first.");
            return c;
        }

        internal async Task New()
        {
            var added = await CustomerForm.Edit(Api, null, Search.Text.Trim());
            if (added == null) return;
            Search.Clear();
            await LoadData();
            Pick(added.Id);
            Say($"{added.Name} added.");
        }

        internal async Task Edit()
        {
            var c = Selected();
            if (c == null) return;
            if (c.Anonymised) { Ui.Error("This customer's data was removed; there is nothing to change."); return; }
            var fresh = await Api.Get<CustomerDto>("customers/" + c.Id);
            if (await CustomerForm.Edit(Api, fresh) == null) return;
            await LoadData();
            Say("Customer saved.");
        }

        /// <summary>Pay later, the limit, the tier and whether the customer is in use.</summary>
        internal async Task OwnerSettings()
        {
            var c = Selected();
            if (c == null) return;
            var v = Ui.Ask("Owner settings - " + c.Name, new[]
            {
                Field.Flag("credit", "Pay later allowed", c.CreditAllowed),
                Field.Text("limit", "Pay later limit (Rs)", c.CreditLimitCents == 0 ? "" : Money.Format(c.CreditLimitCents).Replace(",", "")),
                Field.Choice("tier", "Tier", new[] { "standard", "silver", "gold", "preferred" }, c.Tier),
                Field.Flag("active", "Active", c.Active)
            });
            if (v == null) return;
            long limit = 0;
            if (v["limit"].Trim() != "" && !Money.TryParse(v["limit"], out limit)) { Ui.Error("Enter the limit in rupees."); return; }
            await Api.Put<CustomerDto>("customers/" + c.Id, new CustomerRequest
            { CreditAllowed = v["credit"] == "1", CreditLimitCents = limit, Tier = v["tier"], Active = v["active"] == "1" });
            await LoadData();
            Say("Saved.");
        }

        /// <summary>Takes the customer out of use; the record and the bills stay. "Remove data" is the one that erases.</summary>
        internal async Task Remove()
        {
            var c = Selected();
            if (c == null) return;
            if (!c.Active) { Ui.Info($"{c.Name} is already removed."); return; }
            if (!Ui.ConfirmDestructive($"Remove {c.Name}? Bills are kept. To bring them back, add them again with the same name and telephone, " +
                    "or tick Active in Owner settings.")) return;
            await Api.Post<JObject>($"customers/{c.Id}/deactivate", new { });
            await LoadData();
            Say(c.Name + " removed.");
        }

        internal async Task Anonymise()
        {
            var c = Selected();
            if (c == null) return;
            if (!Ui.ConfirmDestructive($"Remove the name, telephone, address and date of birth of {c.Name}?\nBills stay. This cannot be undone.")) return;
            await Api.Post<CustomerDto>($"customers/{c.Id}/anonymise", new { });
            History.Items.Clear();
            await LoadData();
            Say("Customer data removed.");
        }

        internal async Task LoadHistory(bool more)
        {
            var c = Selected();
            if (c == null) return;
            if (!more || _historyOf != c.Id) { History.Items.Clear(); _historyOf = c.Id; }
            else if (History.Items.Count >= _historyTotal) { Say("There are no older bills."); return; }
            var page = await Api.Get<CustomerHistoryResponse>($"customers/{c.Id}/history?offset={History.Items.Count}");
            _historyTotal = page.Total;
            foreach (var b in page.Bills)
            {
                var row = History.Add(b, Fmt.Time(b.PaidAt), b.BillNo, b.Items, b.Qty, Money.Format(b.NetCents));
                if (b.Status == "cancelled") { row.ForeColor = Theme.Muted; row.SubItems[2].Text = "CANCELLED  " + b.Items; }
            }
            Theme.ApplySort(History);
            Bought.Text = page.Total == 0 ? $"{c.Name} has no bills yet." : $"{c.Name}: {History.Items.Count} of {page.Total} bill(s)";
        }
    }
}
