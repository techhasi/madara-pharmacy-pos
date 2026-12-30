using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Stock expiring soon (US-10).</summary>
    public class ExpiryView : View
    {
        public override string Title => "Expiring";
        public override string MenuText => "Expiry notices";

        internal readonly TextBox Days;
        internal readonly ListView Batches;

        public ExpiryView(Api api) : base(api)
        {
            Days = Make.Box(60, () => Run(LoadData));
            Batches = Make.Grid("Item:320", "Batch:140", "Expiry:110", "Days:60:r", "Qty:80:r");
            Controls.Add(Make.Fill(Batches));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Within days (blank = shop setting)", Days, 240), Make.Button("Show", () => Run(LoadData))));
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            string query = "reports/expiring-batches";
            if (Days.Text.Trim() != "")
            {
                if (!int.TryParse(Days.Text.Trim(), out int days) || days < 0 || days > 3650) { Ui.Error("Enter a number of days."); return; }
                query += "?within_days=" + days;
            }
            var r = await Api.Get<JObject>(query);
            Batches.Items.Clear();
            foreach (var b in r["batches"])
                Batches.Add(b, b["item_name"], b["batch_no"], b["expiry_date"], b["days_to_expiry"], b["remaining_qty"])
                       .ForeColor = Fmt.ExpiryColor((string)b["expiry_date"]);
            Say($"{Batches.Items.Count} batch(es) expiring");
        }
    }
}
