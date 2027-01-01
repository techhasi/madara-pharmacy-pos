using System;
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

        internal readonly TextBox Days;
        internal readonly ListView Batches;
        private readonly Legend _legend = new Legend();
        private readonly Label _none = EmptyNote.Make("Nothing expiring in this period.");
        /// <summary>The band chips; null until the service has said what the bands are.</summary>
        internal FilterBar Bands;
        private readonly Panel _chips;
        private string _shownBands;

        public ExpiryView(Api api) : base(api)
        {
            Days = Make.Box(60, () => Run(LoadData));
            Batches = Make.Grid("Item:260", "Batch:120", "Expiry:110", "Days:60:r", "Qty:70:r", "Band:120");
            Theme.StockList(Batches);
            Theme.KeepColumnsFitted(Batches);
            _chips = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            SizeChanged += (s, e) => WrapChips();
            var card = Make.Fill(Batches);
            card.Controls.Add(_legend);
            Batches.Controls.Add(_none);
            Controls.Add(card);
            Controls.Add(_chips);
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Expiring within (days)", Days, 160), Theme.KeyHint(Make.Button("Show", () => Run(LoadData)), "Enter")));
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

            ShowChips(bands, (int)r["expired"]["batches"], (int)r["expired"]["items"]);
            Bands.Current = typed ? "days" : band == "days" ? "" : band;

            // QP-7: one repaint for the whole list; some thousands of rows took seconds added one at a time
            Batches.BeginUpdate();
            try
            {
                Batches.Items.Clear();
                foreach (var b in r["batches"])
                {
                    int at = bands.FindIndex(x => x.Days == (int)b["band"]);
                    bool gone = (int)b["days_to_expiry"] < 0;
                    var row = Batches.Add(b, b["item_name"], b["batch_no"], b["expiry_date"], b["days_to_expiry"], b["remaining_qty"],
                        gone ? "Expired" : at < 0 ? "" : $"{bands[at].From}-{bands[at].Days} days");
                    row.BackColor = (int)b["days_to_expiry"] < 7 ? Theme.TintRed : Theme.BandTint(at);
                }
                Theme.ApplySort(Batches);
                Theme.FitColumns(Batches);
            }
            finally { Batches.EndUpdate(); }   // a row that cannot be read must not leave the grid frozen
            _none.Visible = Batches.Items.Count == 0;
            int past = Batches.Items.Cast<ListViewItem>().Count(row => (int)((JToken)row.Tag)["days_to_expiry"] < 0);
            Say(past == 0 ? $"{Batches.Items.Count} batch(es) expiring" : $"{Batches.Items.Count} batch(es), {past} already expired");
        }

        /// <summary>With the Expired chip the row no longer fits a narrow window, so it goes onto a second line.</summary>
        private void WrapChips()
        {
            if (Bands != null) Bands.MaximumSize = new Size(Math.Max(200, ClientSize.Width - Padding.Horizontal), 0);
        }

        /// <summary>Every chip counts batches, so they add up; the Expired chip's tip gives the dashboard's count of items.</summary>
        private void ShowChips(List<(int Days, int From, int Count)> bands, int expiredBatches, int expiredItems)
        {
            string key = string.Join(",", bands.Select(b => b.Days));
            if (key != _shownBands)
            {
                _shownBands = key;
                Bands?.Dispose();
                var choices = new[] { ("", "All"), ("expired", "Expired") }.Concat(bands.Select(b => (b.Days.ToString(), $"{b.From}-{b.Days} days"))).ToArray();
                Bands = new FilterBar(() => { Days.Text = ""; Run(LoadData); }, choices);
                _chips.Controls.Add(Bands);
                WrapChips();
                _legend.Show(new[] { (Theme.TintRed, "Expired or under 7 days") }
                    .Concat(bands.Select((b, i) => (Theme.BandTint(i), $"{b.From}-{b.Days} days")))
                    .Concat(bands.Count < Theme.TintedBands ? new[] { (Theme.TintGrey, "Later") } : new (Color, string)[0]).ToArray());
            }
            Bands.Counts(new[] { bands.Sum(b => b.Count) + expiredBatches, expiredBatches }.Concat(bands.Select(b => b.Count)).ToArray());
            Bands.Alarm(expiredBatches > 0 ? "expired" : null);
            Bands.Tip("expired", $"{expiredItems} item{(expiredItems == 1 ? "" : "s")}");
        }
    }
}
