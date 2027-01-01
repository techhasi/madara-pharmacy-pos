using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ClosedXML.Excel;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void Profit_and_loss_and_exceptions_are_shown_and_exported() => Sta(async () =>
        {
            Shop();
            var good = _t.Stock(qty: 20, price: 123456, cost: 100000);
            var loss = _t.Stock(qty: 20, price: 123456, cost: 150000);
            await SellOneEach(good, loss);
            var till = _t.Login("cashier", "C1");
            till.Ok($"shifts/{till.Get("shifts/current").Body["id"]}/cash-movements", new { type = "expense", amount_cents = 5000, reason = "Electricity" });

            var reports = new ReportView(await SignIn("owner", "O1"));
            var f = Host(reports);
            await reports.LoadData();

            reports.Tabs.Current = "pl";
            await reports.ShowTab();
            Application.DoEvents();
            Shot(f, "wpc-profit-loss");
            var lines = Column(reports.Table, 0);
            var figures = Column(reports.Table, 1);
            string Figure(string line) => figures[Array.IndexOf(lines, line)];
            Assert.Equal("4,938.24", Figure("Total sales"));
            Assert.Equal("-61.76", Figure("Gross profit"));
            Assert.Equal("50.00", Figure("      Electricity"));
            Assert.Equal("-111.76", Figure("Net loss"));

            var file = Path.Combine(_t.DataDir, "pl.xlsx");
            ReportView.PickFile = _ => file;
            reports.Export("xlsx");
            using (var book = new XLWorkbook(file))
            {
                var sheet = book.Worksheets.Single();
                Assert.Equal("MADARA PHARMACY", sheet.Cell(1, 1).GetString());
                var net = sheet.Column(1).CellsUsed().Single(c => c.GetString() == "Net loss").CellRight();
                Assert.Equal(XLDataType.Number, net.DataType);
                Assert.Equal(-111.76m, net.GetValue<decimal>());
            }
            var pdf = Path.Combine(_t.DataDir, "pl.pdf");
            ReportView.PickFile = _ => pdf;
            reports.Export("pdf");
            var text = ReadPdf(pdf).Text;
            foreach (var expected in new[] { "MADARA PHARMACY", "PROFIT AND LOSS STATEMENT", "No. 19, Hettipola Road", "TP: 0372281340", "Printed On", "Gross profit" })
                Assert.Contains(expected, text);

            reports.Tabs.Current = "exceptions";
            await reports.ShowTab();
            Application.DoEvents();
            Shot(f, "wpc-exceptions");
            Assert.Contains("Sold below cost", Column(reports.Table, 0));
            reports.Variant.SelectedIndex = Array.FindIndex(ReportView.ExceptionTypes, c => c.Value == "below_cost");
            Assert.Equal("Sold below cost", Assert.Single(Column(reports.Table, 0)));
            var csv = Path.Combine(_t.DataDir, "exceptions.csv");
            ReportView.PickFile = _ => csv;
            reports.Export("csv");
            Assert.Equal(2, File.ReadAllLines(csv).Length);
            var list = Path.Combine(_t.DataDir, "exceptions.pdf");
            ReportView.PickFile = _ => list;
            reports.Export("pdf");
            Assert.Contains("EXCEPTION REPORT", ReadPdf(list).Text);
            reports.Variant.SelectedIndex = Array.FindIndex(ReportView.ExceptionTypes, c => c.Value == "lockout");
            Assert.Empty(reports.Table.Items);
            Shot(f, "wpc-exceptions-empty");

            f.ClientSize = new Size(784, 525);
            reports.Variant.SelectedIndex = 0;
            Application.DoEvents();
            Shot(f, "wpc-exceptions-small");
            reports.Tabs.Current = "pl";
            await reports.ShowTab();
            Application.DoEvents();
            Shot(f, "wpc-profit-loss-small");
            // the other tabs still have their chart
            reports.Tabs.Current = "";
            await reports.ShowTab();
            Application.DoEvents();
            Assert.True(reports.Chart.Visible && reports.Chart.Height > 60);
            Shot(f, "wpc-reports-small-sales");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Cheques_filters_and_tabs_changed_while_loading_are_not_lost() => Sta(async () =>
        {
            var owner = _t.Login("owner");
            foreach (var (number, days) in new[] { ("SOON", 1), ("LATER", 5) })
                owner.Ok("cheques", new { party = "A", cheque_no = number, due_date = TestService.Date(days), amount_cents = 100 });
            var view = new ChequesView(await SignIn("owner", "O1"));
            Host(view);
            await view.LoadData();

            view.DueOnly.Checked = true;            // starts a load for 7 days
            Assert.False(view.Pending.IsCompleted);
            view.DueDays.Value = 2;                 // moved while it runs
            await view.Pending;
            Assert.Equal("SOON", Assert.Single(Column(view.Cheques, 3)));
            Assert.Contains("received Rs 1.00", view.Summary.Text);

            view.DueOnly.Checked = false;
            Find<FlatButton>(view).Single(b => b.Text == "Bank accounts").PerformClick();
            await view.Pending;
            Assert.True(view.Accounts.Visible);
            Assert.Contains("No bank accounts", view.Summary.Text);
            Assert.Empty(_errors);
        });

        [Fact]
        public void A_preparer_sees_the_cheques_and_can_only_mark_one_not_paid() => Sta(async () =>
        {
            _t.Login("owner").Ok("cheques", new { party = "A", cheque_no = "P77", due_date = TestService.Date(0), amount_cents = 100 });
            var view = new ChequesView(await SignIn("preparer", "P1"));
            var f = Host(view);
            await view.LoadData();
            Assert.Equal("Not paid", Assert.Single(Find<FlatButton>(view).Where(b => b.Key != null)).Text);
            Assert.DoesNotContain(Find<FlatButton>(view), b => b.Text == "Reverse entry" || b.Text == "Bank accounts");
            foreach (var key in new[] { Keys.F2, Keys.F4, Keys.F6, Keys.F7, Keys.F9 }) Assert.False(view.HandleKey(key));

            view.Cheques.Items[0].Selected = true;
            Answer(("note", "no funds"));
            Assert.True(view.HandleKey(Keys.F8));
            await view.Pending;
            Assert.StartsWith("Not paid", view.Cheques.Items[0].SubItems[6].Text);
            Shot(f, "wpc-cheques-preparer");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Cheques_and_banking_screen_records_deposits_and_bounces_by_key() => Sta(async () =>
        {
            var x = _t.Stock(qty: 5);
            var owner = _t.Login("owner");
            int supplier = (int)owner.Get("suppliers").Body["suppliers"][0]["id"];
            owner.Ok("supplier-payments", new { supplier_id = supplier, amount_cents = 4000, method = "cheque", cheque_no = "GIVEN1", cheque_date = TestService.Date(2) });

            var view = new ChequesView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            Assert.Equal("GIVEN1", Assert.Single(Column(view.Cheques, 3)));
            foreach (var (text, key) in new[] { ("Received cheque", "F2"), ("Deposit to bank", "F4"), ("Deposited", "F6"), ("Cleared", "F7"),
                                                ("Not paid", "F8"), ("Cancel cheque", "F9"), ("New account", "F2"), ("Cash deposit", "F2") })
                Assert.Equal(key, Find<FlatButton>(view).Single(b => b.Text == text).Key);

            async System.Threading.Tasks.Task Press(Keys key)
            {
                Assert.True(view.HandleKey(key));
                await view.Pending;
            }
            Answer(("party", "Nimal Traders"), ("number", "HAND1"), ("bank", "BOC"), ("amount", "1,250.50"));
            await Press(Keys.F2);
            Assert.Equal(2, view.Cheques.Items.Count);
            Assert.Contains("received Rs 1,250.50, given Rs 40.00", view.Summary.Text);

            await Press(Keys.F4);       // nothing chosen
            Assert.Single(_errors);
            _errors.Clear();

            void Choose(string number)
            {
                view.Cheques.SelectedItems.Clear();
                view.Cheques.Items.Cast<ListViewItem>().Single(i => i.SubItems[3].Text == number).Selected = true;
            }
            Choose("HAND1");
            await Press(Keys.F4);       // no account yet
            Assert.Contains("bank account", Assert.Single(_errors));
            _errors.Clear();

            view.Tabs.Current = "accounts";
            await view.ShowTab();
            Assert.Contains("No bank accounts", view.Summary.Text);
            Shot(f, "wpc-bank-accounts-empty");
            Answer(("bank", "BOC"), ("branch", "Kurunegala"), ("name", "Madara Pharmacy"), ("number", "123-456"));
            await Press(Keys.F2);
            Assert.Equal("BOC", view.Accounts.Items[0].Text);

            view.Tabs.Current = "";
            await view.ShowTab();
            Choose("HAND1");
            Application.DoEvents();
            Shot(f, "wpc-cheques");
            Answer(("slip", "S9"));
            await Press(Keys.F4);
            Choose("HAND1");
            Assert.StartsWith("Deposited", view.Cheques.SelectedItems[0].SubItems[6].Text);
            // F6 on a received cheque asks for the account too
            Answer(("party", "Second Traders"), ("number", "HAND2"), ("amount", "10"));
            await Press(Keys.F2);
            Choose("HAND2");
            Answer(("slip", "S10"));
            await Press(Keys.F6);
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM bank_deposits"));
            Choose("HAND2");
            Answer();
            await Press(Keys.F7);       // cleared, so it is no longer due
            Choose("HAND1");
            Answer(("note", "no funds"));
            await Press(Keys.F8);
            Assert.Contains("no balance was changed", _infos.Last());
            Assert.StartsWith("Not paid", view.Cheques.Items.Cast<ListViewItem>().Single(i => i.SubItems[3].Text == "HAND1").SubItems[6].Text);
            Shot(f, "wpc-cheques-bounced");

            view.DueOnly.Checked = true;
            await view.Pending;
            Assert.Equal("GIVEN1", Assert.Single(Column(view.Cheques, 3)));
            view.DueDays.Value = 1;
            await view.Pending;
            Assert.Empty(view.Cheques.Items);
            Assert.Contains("No cheques to show", view.Summary.Text);
            view.DueOnly.Checked = false;
            await view.Pending;

            view.Tabs.Current = "deposits";
            await view.ShowTab();
            Answer(("amount", "500"), ("slip", "C1"));
            await Press(Keys.F2);
            Assert.Equal(3, view.Deposits.Items.Count);
            Assert.Contains("Rs 510.00 in all", view.Summary.Text);        // the bounced one is out
            Shot(f, "wpc-deposits");

            view.Tabs.Current = "";
            await view.ShowTab();
            // cancelling a cheque given to a supplier warns that the dues are untouched
            _infos.Clear();
            Choose("GIVEN1");
            Answer();
            await Press(Keys.F9);
            Assert.Contains("supplier dues still show this cheque as PAID", Assert.Single(_infos));
            Shot(f, "wpc-cheques-cancelled");

            f.ClientSize = new Size(784, 525);
            await view.ShowTab();
            Application.DoEvents();
            Assert.True(view.Cheques.Height > 120, "the list has no room in the smallest window: " + view.Cheques.Height);
            Shot(f, "wpc-cheques-small");
            Assert.Empty(_answers);
            Assert.Empty(_errors);
        });
    }
}
