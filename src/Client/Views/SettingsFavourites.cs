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
    /// <summary>The "Favourite items" part of Settings: up to 12 quick buttons for the Sale screen.</summary>
    public partial class SettingsView
    {
        private const string FavouriteSection = "Favourite items";
        private const int MostFavourites = 12;

        internal TextBox FavouriteSearch;
        internal ListView FavouriteMatches, FavouriteChosen;
        private Panel _favouritePanel;
        private Label _favouriteCount;
        private readonly List<ItemDto> _chosen = new List<ItemDto>();

        private Panel FavouritePanel()
        {
            FavouriteSearch = Make.Box(260, () => Run(FindFavourite));
            FavouriteMatches = Make.Grid("Name:260", "Generic:160", "Price:90:r");
            FavouriteChosen = Make.Grid("Key:70", "Name:300", "Price:90:r");
            Theme.DisableSort(FavouriteChosen);      // its order is what Move up changes
            var top = Make.Row(DockStyle.Top, Make.Field("Item code or name, then Enter", FavouriteSearch, 280),
                Theme.KeyHint(Make.Button("Search", () => Run(FindFavourite)), "Enter"), Make.Button("Add", () => Run(AddFavouriteChoice), Color.ForestGreen));
            var matches = new Panel { Dock = DockStyle.Top, Height = 120 };
            matches.Controls.Add(FavouriteMatches);
            FavouriteMatches.ItemActivate += (s, e) => Run(AddFavouriteChoice);
            _favouriteCount = new Label { Dock = DockStyle.Top, Height = 28, Font = Theme.Strong, TextAlign = ContentAlignment.BottomLeft };
            var actions = Make.Row(DockStyle.Bottom, Make.Button("Move up", () => Run(MoveFavouriteUp)), Theme.KeyHint(Make.Button("Remove", () => Run(RemoveFavourite)), "Del"));

            _favouritePanel = new Panel { Dock = DockStyle.Fill, Visible = false };
            _favouritePanel.Controls.Add(FavouriteChosen);
            _favouritePanel.Controls.Add(_favouriteCount);
            _favouritePanel.Controls.Add(matches);
            _favouritePanel.Controls.Add(top);
            _favouritePanel.Controls.Add(actions);
            return _favouritePanel;
        }

        public override bool HandleKey(Keys key)
        {
            if (key != Keys.Delete || !FavouriteChosen.Focused) return false;
            Run(RemoveFavourite);
            return true;
        }

        private void ShowFavourites(bool show)
        {
            _favouritePanel.Visible = show;
            if (show) RefreshFavouriteChoices();
        }

        private async void RefreshFavouriteChoices()
        {
            try { await LoadFavouriteChoices(); }
            catch (ApiException ex) { Say(ex.Message); }
        }

        internal async Task LoadFavouriteChoices()
        {
            var list = await Api.Get<FavouriteList>("favourites");
            if (IsDisposed) return;
            _chosen.Clear();
            _chosen.AddRange(list.Items);
            ShowChosen();
        }

        private void ShowChosen(int select = -1)
        {
            FavouriteChosen.Items.Clear();
            for (int i = 0; i < _chosen.Count; i++)
                FavouriteChosen.Add(_chosen[i], i < 9 ? "Alt+" + (i + 1) : "F" + (i + 1), _chosen[i].Name, Money.Format(_chosen[i].SellingPriceCents));
            if (select >= 0 && select < FavouriteChosen.Items.Count) FavouriteChosen.Items[select].Selected = true;
            _favouriteCount.Text = $"On the Sale screen: {_chosen.Count} of {MostFavourites}";
        }

        internal async Task FindFavourite()
        {
            string q = FavouriteSearch.Text.Trim();
            if (q == "") return;
            var found = await Api.Get<ItemSearchResponse>("items/search?limit=30&q=" + Uri.EscapeDataString(q));
            FavouriteMatches.Items.Clear();
            foreach (var item in found.Items) FavouriteMatches.Add(item, item.Name, item.GenericName, Money.Format(item.SellingPriceCents));
            Theme.ResetSort(FavouriteMatches);
            if (FavouriteMatches.Items.Count > 0) FavouriteMatches.Items[0].Selected = true;
        }

        internal async Task AddFavouriteChoice()
        {
            var item = FavouriteMatches.Selected<ItemDto>();
            if (item == null) { Ui.Error("Search and pick an item first."); return; }
            if (_chosen.Any(c => c.Id == item.Id)) return;
            if (_chosen.Count >= MostFavourites) { Ui.Error($"There is room for {MostFavourites}. Remove one first."); return; }
            await SaveFavourites(_chosen.Concat(new[] { item }).ToList(), _chosen.Count);
        }

        internal async Task RemoveFavourite()
        {
            var item = FavouriteChosen.Selected<ItemDto>();
            // saved at once, so it is asked first
            if (item == null || !Ui.ConfirmDestructive($"Remove {item.Name} from the favourite items on the Sale screen?")) return;
            await SaveFavourites(_chosen.Where(c => c != item).ToList(), -1);
        }

        internal async Task MoveFavouriteUp()
        {
            int at = _chosen.IndexOf(FavouriteChosen.Selected<ItemDto>());
            if (at <= 0) return;
            var next = _chosen.ToList();
            (next[at - 1], next[at]) = (next[at], next[at - 1]);
            await SaveFavourites(next, at - 1);
        }

        /// <summary>Saved at once; the Sale screens show it when next opened.</summary>
        private async Task SaveFavourites(List<ItemDto> next, int select)
        {
            await Api.Put<JObject>("favourites", new FavouritesRequest { ItemIds = next.Select(i => i.Id).ToList() });
            _chosen.Clear();
            _chosen.AddRange(next);
            ShowChosen(select);
            Say("Favourite items saved.");
        }
    }
}
