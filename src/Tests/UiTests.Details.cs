using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    /// <summary>The dashboard figures, the menu button, the Expired band and the record pop-up.</summary>
    public sealed partial class UiTests
    {
        [Fact]
        public void Dashboard_tile_figures_are_never_cut_off() => Sta(async () =>
        {
            await SellLarge();
            _t.Stock(expiryDays: -3);
            var dash = new DashboardView(await SignIn("owner", "O1"));
            var f = Host(dash);
            foreach (var size in new[] { new Size(784, 525), new Size(1000, 590), new Size(1700, 900) })
            {
                f.ClientSize = size;
                await dash.LoadData();
                Application.DoEvents();
                foreach (var (value, note) in new[] { (dash.Sales, dash.SalesNote), (dash.Bills, dash.BillsNote), (dash.Stock, dash.StockNote), (dash.Expiry, dash.ExpiryNote) })
                {
                    var drawn = TextRenderer.MeasureText(value.Text, value.Font);
                    Assert.True(value.Height >= value.Font.Height && value.Height >= drawn.Height, $"{value.Text}: {value.Height} px high at {size}");
                    Assert.True(drawn.Width <= value.Width, $"{value.Text}: {drawn.Width} px in {value.Width}x{value.Height} at {size}; rows {value.Parent.Size} card {value.Parent.Parent.Size} font {value.Font.Size} note {note.Bounds} value {value.Bounds} page {value.Parent.Parent.Parent.Size}");
                    Assert.True(value.Bottom <= note.Top, value.Text + " is under its note");
                    var card = value.Parent.Parent;
                    Assert.True(card.RectangleToClient(value.RectangleToScreen(value.ClientRectangle)).Bottom <= card.Height, value.Text + " is outside its tile");
                }
            }
            Shot(f, "35-dashboard-figures");
        });

        [Fact]
        public void The_menu_button_is_left_of_the_logo_and_the_name() => Sta(async () =>
        {
            var main = new MainForm(await SignIn("owner", "O1")) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.Show();
            await Until(() => main.ShopName.Text == "Madara Pharmacy");
            var button = Buttons(main).Single(b => b.AccessibleName == "Show or fold the menu");
            var bar = button.Parent.Controls.Cast<Control>().ToList();
            var logo = bar.OfType<PictureBox>().Single();
            var name = bar.OfType<Label>().Single(l => l.Text == "Madara Pharmacy");
            Assert.True(button.Left < 20 && button.Right <= logo.Left && logo.Right <= name.Left, $"{button.Left}, {logo.Left}, {name.Left}");
            var side = Buttons(main).Single(b => b.Text == "Products").Parent.Parent;
            button.PerformClick();
            Assert.True(side.Width < 100);
            Shot(main, "shell-menu-folded");
            button.PerformClick();
            Assert.Equal(200, side.Width);
            main.Close();
            Assert.Empty(_errors);
        });

        [Fact]
        public void Expired_stock_has_its_own_band_matching_the_dashboard() => Sta(async () =>
        {
            var x = _t.Stock(expiryDays: -12);
            _t.Stock(expiryDays: 20);
            _t.Stock(expiryDays: -1);
            var api = await SignIn("owner", "O1");
            var dash = new DashboardView(api);
            Host(dash);
            await dash.LoadData();
            var view = new ExpiryView(api);
            var f = Host(view);
            await view.LoadData();

            var chips = view.Bands.Controls.OfType<FlatButton>().ToList();
            Assert.Equal("All  3", chips[0].Text);
            Assert.Equal("Expired  2", chips[1].Text);
            Assert.Equal(dash.Expiry.Text + " items", view.Bands.TipOf("expired"));
            Assert.StartsWith("0-30 days", chips[2].Text);
            Assert.Equal(ButtonKind.Alert, chips[1].Kind);
            Shot(f, "stock-9-expiry-all-with-expired");

            chips[1].PerformClick();
            await view.Pending;
            var rows = view.Batches.Items.Cast<ListViewItem>().ToList();
            Assert.Equal(new[] { "-12", "-1" }, rows.Select(r => r.SubItems[3].Text));
            Assert.All(rows, r => { Assert.Equal("Expired", r.SubItems[5].Text); Assert.Equal(Theme.TintRed, r.BackColor); });
            Assert.Equal(ButtonKind.Danger, chips[1].Kind);
            Shot(f, "stock-10-expiry-expired");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Expired_chip_counts_batches_and_is_red_only_when_there_are_any() => Sta(async () =>
        {
            _t.Stock(expiryDays: 20);
            var api = await SignIn("owner", "O1");
            var view = new ExpiryView(api);
            Host(view);
            await view.LoadData();
            FlatButton Chip(int at) => view.Bands.Controls.OfType<FlatButton>().ElementAt(at);
            Assert.Equal("Expired  0", Chip(1).Text);
            Assert.Equal(ButtonKind.Secondary, Chip(1).Kind);

            var x = _t.Stock(expiryDays: -12);
            _t.Sql($@"INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                      SELECT item_id,'OLD2',date(expiry_date,'-1 day'),2,2,cost_cents FROM batches WHERE id={x.Batch}");
            await view.LoadData();
            Assert.Equal(new[] { "All  3", "Expired  2" }, new[] { Chip(0).Text, Chip(1).Text });
            Assert.Equal("1 item", view.Bands.TipOf("expired"));
            Assert.Equal(ButtonKind.Alert, Chip(1).Kind);
            var dash = new DashboardView(api);
            Host(dash);
            await dash.LoadData();
            Assert.Equal("1", dash.Expiry.Text);
        });

        [Fact]
        public void A_long_dose_is_shown_whole() => Sta(async () =>
        {
            string dose = string.Join(" ", Enumerable.Repeat("one tablet after meals with water,", 8)) + " then stop";
            var sheet = new DetailSheet("Prescription 8").Patient().Field("Patient", "Test Patient");
            sheet.Section("Medicines").Columns("Medicine", "Dose", "Days:r");
            for (int i = 0; i < 30; i++) sheet.Row("Amoxicillin 500mg caps", dose, 5);
            using (var form = new DetailsDialog(sheet) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) })
            {
                form.Show();
                Application.DoEvents();
                var grid = Find<DataGridView>(form).Single();
                var cell = grid.Rows[0].Cells[1];
                var room = new Size(grid.Columns[1].Width - cell.InheritedStyle.Padding.Horizontal, int.MaxValue);
                var need = TextRenderer.MeasureText(dose, grid.DefaultCellStyle.Font, room, TextFormatFlags.WordBreak);
                Assert.True(need.Height > grid.DefaultCellStyle.Font.Height * 2, "the dose does not wrap");
                Assert.True(grid.Rows[0].Height >= need.Height, $"row {grid.Rows[0].Height} px, words {need.Height} px");
                Assert.True(grid.Columns.Cast<DataGridViewColumn>().Sum(c => c.Width) <= grid.Width, "a column is off the grid");
                Assert.True(grid.Height >= grid.Rows.Cast<DataGridViewRow>().Sum(r => r.Height), "rows are hidden in the grid");
                Assert.True(form.Height <= Screen.FromControl(form).WorkingArea.Height);
                Assert.True(((ScrollableControl)grid.Parent.Parent).VerticalScroll.Visible);
                Assert.Null(form.CopyButton);
                Assert.Equal(DataGridViewClipboardCopyMode.Disable, grid.ClipboardCopyMode);
                Shot(form, "details-long-dose");
            }
            await System.Threading.Tasks.Task.CompletedTask;
        });

        [Fact]
        public void Print_copy_is_for_cashier_and_owner_and_is_logged_only_when_it_prints() => Sta(async () =>
        {
            var x = _t.Stock(qty: 10, price: 2550);
            var counter = await SignIn("cashier", "C1");
            var slip = await counter.Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 1, UnitPriceCents = 2550 } } });
            await OpenShift(counter);
            await counter.Post<BillResponse>("bills", new CreateBillRequest
            { SlipId = slip.Id, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = 2550 } } });
            long Logged() => _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='bill_reprint'");

            string offered = null;
            Ui.Details = sheet => { offered = sheet.PrintText; return sheet.PrintText != null; };
            async System.Threading.Tasks.Task Open(string user, string station)
            {
                var view = new BillsView(await SignIn(user, station));
                Host(view);
                await view.LoadData();
                view.List.Items[0].Selected = true;
                await view.Details();
            }

            await Open("pharmacist", "P1");
            Assert.Null(offered);
            Assert.Empty(_printed);
            Assert.Equal(0, Logged());

            var print = Printing.Print;
            Printing.Print = (title, doc) => Printing.Failed = true;      // as the real one does when the printer refuses
            await Open("cashier", "C1");
            Assert.Equal("Print copy", offered);
            Assert.Equal(0, Logged());

            Printing.Print = print;
            await Open("cashier", "C1");
            await Open("owner", "O1");
            Assert.Equal(2, _printed.Count);
            Assert.All(_printed, p => Assert.Contains(p.Doc, l => l.Left == "*** COPY ***"));
            Assert.Equal(2, Logged());
        });

        [Fact]
        public void A_record_pop_up_lines_up_its_values_and_closes_from_the_keyboard() => Sta(async () =>
        {
            var sheet = new DetailSheet("Prescription 7").Field("Patient", "Test Patient").Field("SLMC no", "123").Field("Notes", "");
            sheet.Section("Medicines").Columns("Medicine", "Dose", "Days:r").Row("Amoxicillin 500mg caps", "1 x 3", 5);
            Assert.Contains("Patient: Test Patient", sheet.ToText());
            Assert.Contains("Amoxicillin 500mg caps\t1 x 3\t5", sheet.ToText());

            foreach (var key in new[] { Keys.Escape, Keys.Enter })
                using (var form = new DetailsDialog(sheet) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) })
                {
                    form.Show();
                    Application.DoEvents();
                    var pairs = Find<TableLayoutPanel>(form).Single();
                    Assert.Single(Enumerable.Range(0, 3).Select(i => pairs.GetControlFromPosition(1, i).Left).Distinct());
                    Assert.Equal(Theme.Muted, pairs.GetControlFromPosition(0, 0).ForeColor);
                    Assert.Single(Find<DataGridView>(form).Single().Rows.Cast<DataGridViewRow>());
                    Assert.Null(form.PrintButton);
                    Assert.Same(form.CloseButton, form.AcceptButton);
                    Assert.Same(form.CloseButton, form.CancelButton);
                    Shot(form, "details-prescription");
                    var press = typeof(Form).GetMethod("ProcessDialogKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    press.Invoke(form, new object[] { key });
                    Assert.Equal(DialogResult.Cancel, form.DialogResult);
                }
            await System.Threading.Tasks.Task.CompletedTask;
        });
    }
}
