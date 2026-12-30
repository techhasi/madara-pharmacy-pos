using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Daily figures, backup, and bill cancellation (US-06, US-14).</summary>
    public class ReportView : View
    {
        public override string Title => "Reports";

        internal readonly TextBox Date, BillNo;
        internal readonly TextBox Summary;
        private readonly Label _net, _bills, _discount, _returns;

        public ReportView(Api api) : base(api)
        {
            Date = Make.Box(90, () => Run(LoadData));
            Date.Text = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            BillNo = Make.Box(120, () => Run(CancelBill));
            Summary = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Theme.Card, Font = new Font("Consolas", 11f) };

            var tiles = new TableLayoutPanel { Dock = DockStyle.Top, Height = 108, ColumnCount = 4 };
            Label Tile(string caption)
            {
                var value = new Label { Text = "-", Dock = DockStyle.Fill, Font = Theme.Figure, TextAlign = ContentAlignment.MiddleLeft };
                var card = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 10) };
                card.Controls.Add(value);
                card.Controls.Add(new Label { Text = caption, Dock = DockStyle.Top, ForeColor = Theme.Muted, AutoSize = true });
                tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
                tiles.Controls.Add(card);
                return value;
            }
            _net = Tile("Net sales, Rs");
            _bills = Tile("Bills");
            _discount = Tile("Discounts, Rs");
            _returns = Tile("Returns, Rs");

            Controls.Add(Make.Fill(Summary));
            Controls.Add(tiles);
            Controls.Add(Make.Row(DockStyle.Top, Make.Label("Day"), Date, Make.Button("Show", () => Run(LoadData)),
                Make.Button("Back up now", () => Run(BackUp))));
            Controls.Add(Make.Row(DockStyle.Bottom, Make.Label("Cancel bill (within 24 h)"), BillNo,
                Make.Button("Cancel bill", () => Run(CancelBill), Color.Firebrick)));
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            var r = await Api.Get<JObject>("reports/daily-summary?date=" + Uri.EscapeDataString(Date.Text.Trim()));
            string Rs(string key) => "Rs " + Money.Format((long)r[key]);
            var text = new StringBuilder()
                .AppendLine($"Sales for {r["date"]}").AppendLine()
                .AppendLine($"Bills     {r["bills_count"]}")
                .AppendLine($"Gross     {Rs("gross_cents")}")
                .AppendLine($"Discount  {Rs("discount_cents")}")
                .AppendLine($"Net       {Rs("net_cents")}")
                .AppendLine($"Returns   {Rs("returns_cents")}").AppendLine();
            foreach (var m in r["by_payment_method"])
                text.AppendLine($"{m["method"],-9} Rs {Money.Format((long)m["amount_cents"])}");
            var backup = r["backup_status"];
            text.AppendLine().AppendLine($"Last backup: {backup?["state"] ?? "never"} {Fmt.LocalTime((string)backup?["last_run"])}");
            if (backup?["error"] != null) text.AppendLine("Backup error: " + backup["error"]);
            Summary.Text = text.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
            _net.Text = Money.Format((long)r["net_cents"]);
            _bills.Text = (string)r["bills_count"];
            _discount.Text = Money.Format((long)r["discount_cents"]);
            _returns.Text = Money.Format((long)r["returns_cents"]);
        }

        internal async Task BackUp()
        {
            Say("Backing up...");
            var r = await Api.Post<JObject>("backup/run", new { });
            if ((string)r["state"] == "ok") Ui.Info((bool?)r["uploaded"] == true ? "Backup saved and uploaded." : "Backup saved on the main PC (no upload configured).");
            else Ui.Error("Backup failed: " + r["error"]);
            await LoadData();
        }

        internal async Task CancelBill()
        {
            if (BillNo.Text.Trim() == "") return;
            var bill = await Api.Get<BillDetail>("bills?bill_no=" + Uri.EscapeDataString(BillNo.Text.Trim()));
            var items = string.Join("\n", bill.Lines.Select(l => $"{l.Qty} x {l.Name}"));
            var v = Ui.Ask($"Cancel {bill.BillNo} - Rs {Money.Format(bill.NetCents)}", new[]
            {
                Field.Text("reason", "Reason"), Field.Flag("stock", "Put the items back into stock", bill.Status == "paid")
            });
            if (v == null) return;
            if (v["reason"].Trim() == "") { Ui.Error("Enter a reason."); return; }
            if (!Ui.Confirm($"Cancel {bill.BillNo}?\n{items}")) return;

            var r = await Api.Post<JObject>($"bills/{bill.Id}/cancel", new BillCancelRequest { Reason = v["reason"], ReturnToStock = v["stock"] == "1" });
            var note = r["credit_note"].ToObject<CreditNoteResponse>();
            Printing.Print("Credit note " + note.CnNo, Printing.CreditVoucher(note, v["reason"], Api.DisplayName));
            Ui.Info($"{bill.BillNo} cancelled.\nCredit note {note.CnNo} for Rs {Money.Format(note.TotalCents)}.\n" +
                    "If you refund cash, record it as 'paid_out' in the cashier's shift.");
            BillNo.Clear();
            await LoadData();
        }
    }

    /// <summary>Staff accounts and PINs.</summary>
    public class UserView : View
    {
        public override string Title => "Users";
        private static readonly string[] Roles = { "assistant", "preparer", "cashier", "pharmacist", "owner" };

        internal readonly ListView Users;

        public UserView(Api api) : base(api)
        {
            Users = Make.Grid("Username:160", "Name:240", "Role:120", "Active:60");
            Controls.Add(Make.Fill(Users));
            Controls.Add(Make.Row(DockStyle.Top, Make.Button("New user", () => Run(New)), Make.Button("Edit / reset PIN", () => Run(Edit))));
            Users.ItemActivate += (s, e) => Run(Edit);
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            var r = await Api.Get<JObject>("users");
            Users.Items.Clear();
            foreach (var u in r["users"].Select(t => t.ToObject<UserDto>()))
                Users.Add(u, u.Username, u.DisplayName, u.Role, u.Active ? "yes" : "no");
        }

        internal async Task New()
        {
            var v = Ui.Ask("New user", new[]
            {
                Field.Text("username", "Username"), Field.Text("name", "Full name"),
                Field.Choice("role", "Role", Roles), Field.Password("pin", "PIN (4-6 digits)")
            });
            if (v == null) return;
            await Api.Post<UserDto>("users", new UserRequest { Username = v["username"], DisplayName = v["name"], Role = v["role"], Pin = v["pin"] });
            await LoadData();
        }

        internal async Task Edit()
        {
            var user = Users.Selected<UserDto>();
            if (user == null) return;
            var v = Ui.Ask("Edit " + user.Username, new[]
            {
                Field.Text("name", "Full name", user.DisplayName), Field.Choice("role", "Role", Roles, user.Role),
                Field.Password("pin", "New PIN (blank = keep)"), Field.Flag("active", "Active", user.Active)
            });
            if (v == null) return;
            await Api.Patch<UserDto>("users/" + user.Id, new UserRequest
            {
                DisplayName = v["name"], Role = v["role"], Pin = v["pin"] == "" ? null : v["pin"], Active = v["active"] == "1"
            });
            await LoadData();
        }
    }

    /// <summary>Shop settings.</summary>
    public class SettingsView : View
    {
        public override string Title => "Settings";

        internal readonly ListView Settings;

        public SettingsView(Api api) : base(api)
        {
            Settings = Make.Grid("Setting:320", "Value:420");
            Controls.Add(Make.Fill(Settings));
            Controls.Add(Make.Row(DockStyle.Top, Make.Button("Change", () => Run(Change))));
            Settings.ItemActivate += (s, e) => Run(Change);
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            var r = await Api.Get<JObject>("settings");
            Settings.Items.Clear();
            foreach (var s in r["settings"]) Settings.Add(s, s["key"], s["value"]);
        }

        internal async Task Change()
        {
            var setting = Settings.Selected<JToken>();
            if (setting == null) return;
            string key = (string)setting["key"];
            var v = Ui.Ask(key, new[] { Field.Text("value", "Value", (string)setting["value"]) });
            if (v == null) return;
            await Api.Put<JObject>("settings/" + Uri.EscapeDataString(key), new UpdateSettingRequest { Value = v["value"] });
            await LoadData();
        }
    }
}
