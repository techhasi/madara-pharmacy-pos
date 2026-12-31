using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>Monthly sales targets and commission per staff member (US-42). A report only: nothing is paid here.</summary>
    public class TargetsView : View
    {
        public override string Title => "Targets";
        public override string MenuText => "Targets";

        internal readonly TextBox Month;
        internal readonly ListView Staff;
        internal readonly Label Shop, Note;
        private TargetList _targets = new TargetList();

        private class Row { public StaffTarget Target; public CommissionRow Figures; }

        public TargetsView(Api api) : base(api)
        {
            Month = Make.Box(80, () => Run(LoadData));
            Month.Text = DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            Staff = Make.Grid("Staff:150", "Target Rs:95:r", "Sales Rs:95:r", "Returns Rs:90:r", "Net Rs:95:r", "Of target:80:r", "Rate %:65:r", "Commission Rs:120:r");
            Shop = Make.Label("", true);
            Note = Make.Label("Sales count for the cashier who took the payment, less returns. Commission is a report, not a payment.");

            var card = Make.Fill(Staff);
            Controls.Add(card);
            Controls.Add(Make.Row(DockStyle.Top, Shop));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Month (yyyy-MM)", Month, 150), Theme.KeyHint(Make.Button("Show", () => Run(LoadData), Theme.Accent), "F5"),
                Theme.KeyHint(Make.Button("Shop target", () => Run(SetShopTarget)), "F2"), Theme.KeyHint(Make.Button("Staff target", () => Run(SetStaffTarget)), "Enter"),
                Theme.KeyHint(Make.Button("Commission rate", () => Run(SetRate)), "F4")));
            Controls.Add(Make.Row(DockStyle.Bottom, Note));
            ColumnFit.Keep(Staff, 0, 150, "Rate %", "Returns Rs", "Sales Rs");
            Staff.ItemActivate += (s, e) => Run(SetStaffTarget);
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            if (!DateTime.TryParseExact(Month.Text.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first))
            { Ui.Error("Type the month as yyyy-MM, for example 2027-01."); return; }
            string Iso(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            _targets = await Api.Get<TargetList>("targets?month=" + Month.Text.Trim());
            var report = await Api.Get<CommissionReport>($"commission?from={Iso(first)}&to={Iso(first.AddMonths(1).AddDays(-1))}");

            Staff.Items.Clear();
            var ids = _targets.Staff.Select(t => t.UserId).Union(report.Staff.Select(r => r.UserId));
            foreach (int id in ids)
            {
                var f = report.Staff.FirstOrDefault(r => r.UserId == id) ?? new CommissionRow { UserId = id };
                var t = _targets.Staff.FirstOrDefault(x => x.UserId == id) ?? new StaffTarget { UserId = id, Name = f.Name, RateBps = f.RateBps };
                Staff.Add(new Row { Target = t, Figures = f }, t.Name, t.TargetCents == 0 ? "-" : Money.Format(t.TargetCents),
                    Money.Format(f.SalesCents), Money.Format(f.ReturnsCents), Money.Format(f.NetCents), Percent(f.NetCents, t.TargetCents),
                    Money.Format(t.RateBps), Money.Format(f.CommissionCents));
            }
            Theme.ApplySort(Staff);
            ColumnFit.Fit(Staff);
            long net = report.Staff.Sum(r => r.NetCents);
            Shop.Text = _targets.ShopCents == 0 ? $"Shop: Rs {Money.Format(net)} so far - no target set for {_targets.Month}"
                : $"Shop: Rs {Money.Format(net)} of Rs {Money.Format(_targets.ShopCents)} ({Percent(net, _targets.ShopCents)})";
        }

        internal static string Percent(long net, long target) => target <= 0 ? "-" : (net * 100 / target) + "%";

        internal Task SetShopTarget() => AskTarget(0, "Shop", _targets.ShopCents);

        internal Task SetStaffTarget()
        {
            var row = Staff.Selected<Row>();
            if (row == null) { Ui.Error("Choose a staff member in the list first."); return Task.CompletedTask; }
            return AskTarget(row.Target.UserId, row.Target.Name, row.Target.TargetCents);
        }

        private async Task AskTarget(int user, string name, long current)
        {
            var v = Ui.Ask($"Monthly target - {name}", new[] { Field.Text("amount", $"Rs per month from {_targets.Month} (0 = none)", current == 0 ? "" : Money.Format(current)) });
            if (v == null) return;
            if (!Money.TryParse(v["amount"], out long cents)) { Ui.Error("Enter an amount in rupees, for example 500000."); return; }
            await Api.Put<object>("targets", new TargetRequest { Month = _targets.Month, UserId = user, AmountCents = cents });
            Say("Target saved.");
            await LoadData();
        }

        internal async Task SetRate()
        {
            var row = Staff.Selected<Row>();
            if (row == null) { Ui.Error("Choose a staff member in the list first."); return; }
            var v = Ui.Ask($"Commission - {row.Target.Name}", new[] { Field.Text("rate", "Percent of net sales (e.g. 1.5)", Money.Format(row.Target.RateBps)) });
            if (v == null) return;
            // a percent with two decimals is exactly its basis points
            if (!Money.TryParse(v["rate"], out long bps) || bps > 10000) { Ui.Error("Enter a percent from 0 to 100."); return; }
            await Api.Put<object>("commission/rates", new CommissionRateRequest { UserId = row.Target.UserId, RateBps = (int)bps });
            Say("Commission rate saved.");
            await LoadData();
        }
    }
}
