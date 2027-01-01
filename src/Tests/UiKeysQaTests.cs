using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        // "Del never removes without a confirm whose default is No": both of these are saved the moment they are removed
        [Fact]
        public void Del_asks_before_a_saved_count_figure_note_or_favourite_is_removed() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10);
            var owner = await SignIn("owner", "O1");

            var count = new StockCountView(owner);
            var f = Host(count);
            await count.LoadData();
            Answer(("name", "Shelf"), ("scope", "Everything"));
            await count.NewCount();
            count.Batches.Items[0].Selected = true;
            count.Counted.Text = "9";
            await count.Save();
            var asked = SayNo();
            await Del(count, count.Batches);
            Assert.Contains("batch", Assert.Single(asked));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM stock_count_lines"));

            Answer(("note", "Loose strip"), ("qty", "2"));
            await count.AddNote();
            await count.ToggleReview();
            int note = count.Differences.Items.Cast<ListViewItem>().Single(r => ((StockCountLine)r.Tag).BatchId == 0).Index;
            asked = SayNo();
            await Del(count, count.Differences, note);
            Assert.Contains("Loose strip", Assert.Single(asked));
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM stock_count_lines"));

            await owner.Put<object>("favourites", new FavouritesRequest { ItemIds = new List<int> { x.Item } });
            var settings = new SettingsView(owner);
            var f1 = Host(settings);
            await settings.LoadData();
            settings.Sections.Single(b => b.Text == "Favourite items").PerformClick();
            await settings.LoadFavouriteChoices();
            asked = SayNo();
            await Del(settings, settings.FavouriteChosen);
            Assert.Single(asked);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM favourite_keys"));
            Assert.Empty(_errors);
        });

        // Esc closes dialogs: a Yes/No MessageBox ignores it, so the routine question is not one
        [Theory]
        [InlineData(Keys.Escape, false)]
        [InlineData(Keys.Return, true)]
        public void The_routine_question_is_closed_by_Esc_as_no_and_Enter_as_yes(Keys key, bool yes) => Sta(() =>
        {
            bool? answer = null;
            Exception failure = null;
            int waiting = 0, shown = 0;     // counted apart, so a tick before the box appears does not skip sending the key
            var timer = new System.Windows.Forms.Timer { Interval = 150 };
            timer.Tick += (s, e) =>
            {
                var box = Application.OpenForms.Cast<Form>().LastOrDefault(f => f.Modal);
                if (box == null) { if (++waiting > 20) failure = new InvalidOperationException("no form was shown"); return; }
                if (++shown == 1) Send(box.ActiveControl ?? box, key);
                else if (shown > 10) { failure = new InvalidOperationException(key + " did not close it"); box.DialogResult = DialogResult.Abort; }
            };
            timer.Start();
            answer = Ui.ShowConfirm("No customer found for \"A & B\".\nAdd a new customer?");
            timer.Dispose();
            Assert.Null(failure);
            Assert.Equal(yes, answer);
            return System.Threading.Tasks.Task.CompletedTask;
        });

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        private static void Send(Control on, Keys key) => PostMessage(on.Handle, 0x0100, (IntPtr)(int)key, IntPtr.Zero);
    }
}
