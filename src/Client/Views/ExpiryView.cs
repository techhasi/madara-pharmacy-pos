using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Stock expiring soon (US-10), in the shop's expiry bands.</summary>
    public class ExpiryView : View
    {
        public override string Title => "Expiring";
        public override string MenuText => "Expiry notices";

        // one per band, nearest first; further bands stay grey
        private static readonly Color[] BandColours = { Theme.Warning, Color.FromArgb(150, 112, 0), Color.FromArgb(86, 122, 24), Theme.AccentDark, Theme.Muted };

        internal readonly TextBox Days;
        internal readonly ListView Batches;
        /// <summary>The band chips; null until the service has said what the bands are.</summary>
        internal FilterBar Bands;
        private readonly Panel _chips;
        private string _shownBands;

        public ExpiryView(Api api) : base(api)
        {
            Days = Make.Box(60, () => Run(LoadData));
            Batches = Make.Grid("Item:260", "Batch:120", "Expiry:110", "Days:60:r", "Qty:70:r", "Band:120");
            Theme.KeepColumnsFitted(Batches);
            _chips = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            Controls.Add(Make.Fill(Batches));
            Controls.Add(_chips);
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Or within days", Days, 160), Make.Button("Show", () => Run(LoadData))));
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            string query = "reports/expiring-batches";
            string band = Bands?.Current ?? "";
            bool typed = Days.Text.Trim() != "";
            if (typed)
            {
                if (!int.TryParse(Days.Text.Trim(), out int days) || days < 0 || days > 3650) { Ui.Error("Enter a number of days."); return; }
                query += "?within_days=" + days;
            }
            else if (band != "" && band != "days") query += "?band=" + band;

            var r = await Api.Get<JObject>(query);
            // "All" means up to the furthest band, which is only known once the bands are
            var bands = r["bands"].Select(b => (Days: (int)b["days"], From: (int)b["from"], Count: (int)b["count"])).ToList();
            if (!typed && (band == "" || band == "days") && bands.Count > 0)
                r = await Api.Get<JObject>("reports/expiring-batches?within_days=" + bands[bands.Count - 1].Days);

            ShowChips(bands);
            Bands.Current = typed ? "days" : band == "days" ? "" : band;

            Batches.Items.Clear();
            foreach (var b in r["batches"])
            {
                int at = bands.FindIndex(x => x.Days == (int)b["band"]);
                var row = Batches.Add(b, b["item_name"], b["batch_no"], b["expiry_date"], b["days_to_expiry"], b["remaining_qty"],
                    at < 0 ? "" : $"{bands[at].From}-{bands[at].Days} days");
                row.ForeColor = (int)b["days_to_expiry"] < 7 ? Theme.Danger : at < 0 ? Theme.Muted : BandColours[System.Math.Min(at, BandColours.Length - 1)];
            }
            Theme.FitColumns(Batches);
            Say($"{Batches.Items.Count} batch(es) expiring");
        }

        private void ShowChips(List<(int Days, int From, int Count)> bands)
        {
            string key = string.Join(",", bands.Select(b => b.Days));
            if (key != _shownBands)
            {
                _shownBands = key;
                Bands?.Dispose();
                var choices = new[] { ("", "All") }.Concat(bands.Select(b => (b.Days.ToString(), $"{b.From}-{b.Days} days"))).ToArray();
                Bands = new FilterBar(() => { Days.Text = ""; Run(LoadData); }, choices);
                _chips.Controls.Add(Bands);
            }
            Bands.Counts(new[] { bands.Sum(b => b.Count) }.Concat(bands.Select(b => b.Count)).ToArray());
        }
    }
}
