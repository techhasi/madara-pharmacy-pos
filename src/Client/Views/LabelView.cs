using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>Find a medicine, fill in the dose and print its label. A name not in the catalogue can be typed.</summary>
    public class LabelView : View
    {
        public override string Title => "Labels";

        internal readonly TextBox Search;
        internal readonly ListView Items;
        internal readonly LabelEditor Editor = new LabelEditor { Dock = DockStyle.Fill };
        private readonly Timer _debounce = new Timer { Interval = 250 };
        private int _searchNo;
        private readonly Label _none = EmptyNote.Make("Type a name above.");

        public LabelView(Api api) : base(api)
        {
            Search = Make.Box(200);
            Items = Make.Grid("Medicine:220");

            var left = new Panel { Dock = DockStyle.Left, Width = 230 };
            Items.Controls.Add(_none);
            left.Controls.Add(Make.Fill(Items));
            left.Controls.Add(Make.Row(DockStyle.Top, Make.Field("Search medicine", Search, 220)));
            var card = new CardPanel { Dock = DockStyle.Fill };
            card.Controls.Add(Editor);

            Controls.Add(card);
            Controls.Add(new Panel { Dock = DockStyle.Left, Width = 10 });
            Controls.Add(left);

            Search.TextChanged += (s, e) => { _debounce.Stop(); _debounce.Start(); };
            _debounce.Tick += async (s, e) =>
            {
                _debounce.Stop();
                try { await Find(); }
                catch (ApiException ex) { Say(ex.Message); }
            };
            Items.SelectedIndexChanged += (s, e) =>
            {
                if (Theme.Sorting(Items)) return;
                var item = Items.Selected<ItemDto>();
                if (item != null) Editor.Start(item.Name, itemId: item.Id);
            };
            Disposed += (s, e) => _debounce.Dispose();
        }

        public override void Activated()
        {
            Editor.Patient.Clear();         // never carry a name over to the next customer
            Run(LoadData);
            Search.Focus();
        }

        internal async Task LoadData() => Editor.Apply(await LabelSettings.Load(Api));

        internal async Task Find()
        {
            _debounce.Stop();
            int no = ++_searchNo;
            string q = Search.Text.Trim();
            if (q.Length == 0) { Items.Items.Clear(); _none.Text = "Type a name above."; _none.Visible = true; return; }
            var found = await Api.Get<ItemSearchResponse>("items/search?limit=50&q=" + Uri.EscapeDataString(q));
            if (no != _searchNo) return;        // a newer search has overtaken this one
            Items.Items.Clear();
            foreach (var item in found.Items) Items.Add(item, item.Name);
            Theme.ApplySort(Items);
            _none.Text = "No medicine matches.";
            _none.Visible = Items.Items.Count == 0;
        }
    }
}
