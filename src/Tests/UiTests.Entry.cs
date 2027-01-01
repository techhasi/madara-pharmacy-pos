using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    /// <summary>
    /// A trading day typed into the screens with real data. After each piece of work the grids, the record pop-up,
    /// the dashboard and the reports are read back and compared with figures worked out by hand.
    /// </summary>
    public sealed partial class UiTests
    {
        [Fact]
        public void Ticking_chosen_staff_signs_their_counter_out_at_the_next_screen() => Sta(async () =>
        {
            WindowsFormsSynchronizationContext.AutoInstall = false;
            var api = await SignIn("assistant", "A1");
            var main = new MainForm(api) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.Show();
            async Task Press(string menu)
            {
                Find<FlatButton>(main).Single(b => b.Text == menu).PerformClick();
                for (int i = 0; i < 100; i++) await Task.Delay(5);
            }
            await Press("Customers");
            var owner = await SignIn("owner", "O1");
            int id = (int)_t.Count("SELECT id FROM users WHERE username='assistant'");
            await owner.Patch<UserDto>("users/" + id, new UserRequest { CanManageStock = true });
            Assert.False(main.LoggedOut);                  // not in the middle of what is on the screen
            await Press("Labels");
            Assert.True(main.LoggedOut);
            Assert.Contains("log in again", _errors.Single());
        }, 30);

        // opened as the sign-in window opens it: nothing resizes it afterwards
        [Theory]
        [InlineData("owner")]
        [InlineData("assistant")]
        public void The_main_window_opens_with_its_first_screen_filling_it(string who) => Sta(async () =>
        {
            var main = new MainForm(await SignIn(who)) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
            main.Show();
            for (int i = 0; i < 100; i++) await Task.Delay(5);
            var view = Find<Madara.Client.View>(main).Single(v => v.Visible);
            Shot(main, "entry-00-main-" + who);
            // measured against the window, which a 1024 x 768 screen makes narrower than its default
            Assert.True(view.Width >= main.ClientSize.Width - 260 && view.Height >= main.ClientSize.Height - 170, $"the screen is {view.Width} x {view.Height} in a window of {main.ClientSize}");
            Assert.False(((ScrollableControl)view.Parent.Parent).AutoScroll, "the window opens needing scroll bars");
            main.Close();
        });

        private static string Row(ListView list, string first)
            => string.Join("|", list.Items.Cast<ListViewItem>().Single(r => r.Text == first).SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text));

        private static string Rows(ListView list)
            => string.Join("\n", list.Items.Cast<ListViewItem>().Select(r => string.Join("|", r.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text))));

        private static void Select(ListView list, Func<ListViewItem, bool> which)
        {
            list.SelectedItems.Clear();
            list.Items.Cast<ListViewItem>().First(which).Selected = true;
        }

        private async Task Settled(Madara.Client.View view)
        {
            await view.Pending;
            await Task.Delay(30);
            await view.Pending;
        }

        /// <summary>The owner's dashboard and reports must both show these takings.</summary>
        private async Task Takings(Api owner, string shot, int bills, string net, string gross, string returns, int toDispense)
        {
            AsOfNow();
            var dash = new DashboardView(owner);
            var f = Host(dash);
            await dash.LoadData();
            Assert.Equal(net, dash.Sales.Text);
            Assert.Equal(bills.ToString(), dash.Bills.Text);
            Assert.StartsWith(toDispense + " to dispense", dash.BillsNote.Text);
            Shot(f, "entry-" + shot + "-dashboard");
            f.Close();

            var reports = new ReportView(owner);
            var f2 = Host(reports);
            await reports.LoadData();
            reports.Tabs.Current = "day";
            await reports.ShowTab();
            await Settled(reports);
            Assert.Contains("Bills     " + bills, reports.Summary.Text);
            Assert.Contains("Gross     Rs " + gross, reports.Summary.Text);
            Assert.Contains("Net       Rs " + net, reports.Summary.Text);
            Assert.Contains("Returns   Rs " + returns, reports.Summary.Text);
            Shot(f2, "entry-" + shot + "-report");
            f2.Close();
        }

        private async Task<string> Sell(SlipView slips, string code, int qty)
        {
            await slips.DoSearch(code);
            slips.Items.Items[0].Selected = true;
            slips.Qty.Text = qty.ToString();
            await slips.AddSelected();
            return code;
        }

        private async Task<string> SaveSlip(SlipView slips)
        {
            await slips.Confirm();
            return _printed.Last().Doc.Single(l => l.Barcode != null).Barcode;
        }

        /// <summary>Takes payment for a slip at the cashier screen and gives back the invoice number.</summary>
        private async Task<string> Charge(CashierView cashier, string slip, string cash)
        {
            cashier.SlipNo.Text = slip;
            await cashier.LoadSlip();
            cashier.Cash.Text = cash;
            await cashier.Pay();
            await Settled(cashier);
            return _printed.Last().Doc.Single(l => l.Barcode != null).Barcode;
        }

        private async Task BillDetails(Api owner, string billNo, string shot, params string[] expected)
        {
            AsOfNow();
            var bills = new BillsView(owner);
            var f = Host(bills);
            await bills.LoadData();
            Select(bills.List, r => r.Text == billNo);
            await bills.Details();
            foreach (var text in expected) Assert.Contains(text, _sheet.ToText());
            Shot(f, "entry-" + shot + "-bills");
            f.Close();
            using (var dialog = new DetailsDialog(_sheet) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) })
            {
                dialog.Show();
                Shot(dialog, "entry-" + shot + "-details");
                dialog.Close();
            }
        }

        private long Stock(string batch) => _t.Count($"SELECT remaining_qty FROM batches WHERE batch_no='{batch}'");

        // the service has no clock to inject and the screens ask for "today", so the records are brought to this moment
        // before they are read: a run that passes midnight still finds them
        private void AsOfNow()
        {
            _t.Sql("UPDATE bills SET paid_at=datetime('now')");
            foreach (var (table, column) in new[] { ("credit_notes", "issued_at"), ("customer_ledger", "at") })
                _t.Sql($"UPDATE {table} SET {column}=strftime('%Y-%m-%dT%H:%M:%fZ','now')");
        }

        [Fact]
        public void A_day_typed_into_the_screens_reads_back_right_everywhere()
        {
            Api owner = null, assistant = null, cashierApi = null, pharmacist = null;
            const string later = "2099-01-31", latest = "2099-06-30";      // fixed, and later than the first batch
            var forms = new List<Form>();
            string bill1 = null, wholesaleBill = null, heldBill = null, quoteBill = null, creditBill = null;

            // goods received with bonus units, then a supplier payment
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                owner = await SignIn("owner", "O1");
                assistant = await SignIn("assistant", "A1");
                cashierApi = await SignIn("cashier", "C1");
                pharmacist = await SignIn("pharmacist", "P1");

                var grn = new GrnView(owner);
                var f = Host(grn);
                Answer(("name", "Lanka Distributors"), ("credit", "30"));
                await grn.NewSupplier();
                foreach (var (code, name) in new[] { ("PCM500", "Paracetamol 500mg"), ("AMX250", "Amoxicillin 250mg"), ("CET10", "Cetirizine 10mg") })
                {
                    Answer(("code", code), ("name", name));
                    await grn.NewItem();
                }
                grn.InvoiceNo.Text = "INV-1";
                grn.Gross.Text = grn.InvoiceValue.Text = "900";
                foreach (var (code, batch, qty, free, cost, sell, whole) in new[]
                {
                    ("PCM500", "A1", "100", "10", "2.00", "3.00", "2.50"), ("AMX250", "B1", "50", "0", "10.00", "15.00", "12.00"),
                    ("CET10", "C1", "40", "0", "5.00", "8.00", "6.50")
                })
                {
                    grn.Item.Text = code;
                    Line(("batch", batch), ("expiry", later), ("received", qty), ("free", free), ("cost", cost), ("sell", sell), ("wholesale", whole));
                    await grn.AddLine();
                }
                Assert.Contains("matches the invoice", grn.Totals.Text);
                Assert.Equal("10", grn.Lines.Items[0].SubItems[4].Text);
                Shot(f, "entry-01-grn-lines");
                await grn.Save();
                Assert.Equal(new long[] { 110, 50, 40 }, new[] { Stock("A1"), Stock("B1"), Stock("C1") });

                var suppliers = new SuppliersView(owner);
                var f2 = Host(suppliers);
                await suppliers.LoadData();
                Assert.Equal("900.00", suppliers.Accounts.Items[0].SubItems[3].Text);
                suppliers.Pick((int)_t.Count("SELECT id FROM suppliers"));
                await Settled(suppliers);
                Answer(("amount", "400"), ("method", "cash"));
                await suppliers.RecordPayment();
                Assert.Equal("500.00", suppliers.Accounts.Items[0].SubItems[3].Text);
                Shot(f2, "entry-02-supplier-paid");
                suppliers.Tabs.Current = "statement";
                await suppliers.ShowTab();
                Assert.Contains("900.00", Rows(suppliers.Entries));
                Assert.Contains("400.00", Rows(suppliers.Entries));
                Shot(f2, "entry-02b-supplier-statement");
                f.Close();
                f2.Close();
            }, 30);

            // a purchase order, then the goods against it; then a price update
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                var orders = new PurchaseOrderView(owner);
                var f = Host(orders);
                var real = PurchaseOrderForm.Open;
                PurchaseOrderForm.Open = async form =>
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-4000, -4000);
                    form.Show();
                    for (int i = 0; i < 200 && form.Supplier.Items.Count == 0; i++) await Task.Delay(10);
                    form.Supplier.SelectedIndex = 0;
                    form.Item.Text = "PCM500";
                    form.Qty.Text = "30";
                    await form.Add();
                    Shot(form, "entry-03-order-form");
                    await form.Save();
                };
                try { await orders.New(); }
                finally { PurchaseOrderForm.Open = real; }
                await Settled(orders);
                Select(orders.Orders, r => true);
                await orders.MarkSent();
                await Settled(orders);
                Shot(f, "entry-03b-order-sent");

                var grn = new GrnView(owner);
                var f2 = Host(grn);
                await grn.LoadSuppliers();
                await grn.ReceiveOrder((int)_t.Count("SELECT id FROM purchase_orders"));
                Line(("batch", "A2"), ("expiry", latest), ("cost", "2.00"), ("sell", "3.00"), ("wholesale", "2.50"));
                await grn.EnterOrderLine();
                Assert.Equal("30", grn.Lines.Items[0].SubItems[3].Text);
                grn.InvoiceNo.Text = "INV-2";
                grn.Gross.Text = grn.InvoiceValue.Text = "60";
                Shot(f2, "entry-03c-order-receiving");
                await grn.Save();
                Assert.Equal(30, Stock("A2"));
                orders.Filters.Current = "all";
                await orders.LoadData();
                Assert.Contains("received", Rows(orders.Orders), StringComparison.OrdinalIgnoreCase);
                Shot(f, "entry-03d-order-received");

                var prices = new PriceUpdateView(owner);
                var f3 = Host(prices);
                await prices.LoadData();
                prices.Search.Text = "Cetirizine";
                prices.Selling.Text = "10";
                await prices.ShowPreview();
                Assert.Contains("CET10|Cetirizine 10mg|5.00|8.00|8.80", Rows(prices.Preview));
                Shot(f3, "entry-04-price-preview");
                await prices.Apply();
                Assert.Equal(880, _t.Count("SELECT selling_price_cents FROM item_prices WHERE item_id=(SELECT id FROM items WHERE code='CET10') ORDER BY id DESC LIMIT 1"));
                Assert.Equal(650, _t.Count("SELECT wholesale_price_cents FROM item_prices WHERE item_id=(SELECT id FROM items WHERE code='CET10') ORDER BY id DESC LIMIT 1"));
                var items = new ItemsView(owner);
                var f4 = Host(items);
                await items.LoadData();
                Assert.Contains("8.80", Rows(items.List));
                Shot(f4, "entry-04b-items");
                foreach (var open in new[] { f, f2, f3, f4 }) open.Close();
            }, 30);

            // a multi-line sale with a discount and two payments, a part return and its refund
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                var slips = new SlipView(assistant);
                var f = Host(slips);
                await Sell(slips, "PCM500", 10);
                await Sell(slips, "AMX250", 4);
                await Sell(slips, "CET10", 5);
                Assert.Equal("Total Rs 134.00", slips.Total.Text);
                Shot(f, "entry-05-slip");
                string slip = await SaveSlip(slips);

                var cashier = new CashierView(cashierApi);
                var f2 = Host(cashier);
                Answer(("float", "1000"));
                await cashier.OpenShift();
                cashier.SlipNo.Text = slip;
                await cashier.LoadSlip();
                cashier.DiscountType.SelectedItem = "rupees";
                cashier.DiscountValue.Text = "4";
                cashier.DiscountReason.Text = "regular";
                cashier.Cash.Text = "100";
                cashier.Method.SelectedItem = "card";
                cashier.Other.Text = "30";
                cashier.CardCompany.SelectedIndex = 0;
                cashier.CardLast4.Text = "1234";
                Assert.Equal("Change Rs 0.00", cashier.Change.Text);
                Shot(f2, "entry-05b-split-payment");
                await cashier.Pay();
                await Settled(cashier);
                bill1 = _printed.Last().Doc.Single(l => l.Barcode != null).Barcode;
                Assert.Equal(new long[] { 100, 46, 35 }, new[] { Stock("A1"), Stock("B1"), Stock("C1") });
                await BillDetails(owner, bill1, "05c", "Net Rs: 130.00", "Discount: 4.00 regular", "Amoxicillin 250mg", "card");

                var returns = new CreditNoteView(cashierApi);
                var f3 = Host(returns);
                returns.BillNo.Text = bill1;
                await returns.LoadBill();
                Select(returns.BillLines, r => r.Text == "Amoxicillin 250mg");
                Answer(("qty", "1"), ("stock", "1"));
                await returns.AddFromBill();
                returns.Reason.Text = "one too many";
                Shot(f3, "entry-06-return");
                await returns.Issue();
                Assert.Equal("15.00", Money.Format(returns.Note.TotalCents));
                Assert.Equal(47, Stock("B1"));
                Answer(("amount", "15"));
                await returns.Refund();
                Assert.Equal(0, returns.Note.BalanceCents);
                Assert.Contains("Balance Rs 0.00", returns.Balance.Text);
                Shot(f3, "entry-06b-refunded");
                foreach (var open in new[] { f, f2, f3 }) open.Close();
                await Takings(owner, "06", 1, "130.00", "134.00", "15.00", 1);
            }, 30);

            // wholesale, a held sale resumed, and a quotation turned into a bill
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                var slips = new SlipView(owner);
                var f = Host(slips);
                var cashier = new CashierView(cashierApi);
                var f2 = Host(cashier);
                await cashier.RefreshShift();

                Answer(("buyer", "City Clinic"));
                slips.ToggleWholesale();
                await Sell(slips, "PCM500", 20);
                Assert.Equal("Wholesale Rs 50.00", slips.Total.Text);
                Shot(f, "entry-07-wholesale-slip");
                wholesaleBill = await Charge(cashier, await SaveSlip(slips), "50");
                Assert.Contains(_printed.Last().Doc, l => (l.Left ?? "").Contains("City Clinic"));
                Shot(_printed.Last().Doc, "entry-07b-wholesale-invoice");
                await BillDetails(owner, wholesaleBill, "07c", "City Clinic", "50.00");

                await Sell(slips, "CET10", 2);
                Answer(("name", "Kamal"));
                await slips.Hold();
                Assert.Empty(slips.Lines);
                Answer(("action", "Resume"));
                await slips.HeldSales();
                Assert.Equal("Total Rs 17.60", slips.Total.Text);
                Shot(f, "entry-08-held-resumed");
                heldBill = await Charge(cashier, await SaveSlip(slips), "20");
                Assert.Contains(_printed.Last().Doc, l => l.Left == "Change" && l.Right == "2.40");
                Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM slips WHERE status='open'"));

                await Sell(slips, "AMX250", 2);
                await slips.Quotation();
                Shot(_printed.Last().Doc, "entry-09-quotation");
                slips.HandleKey(Keys.Escape);
                Assert.Empty(slips.Lines);
                Answer(("action", "Convert to slip"));
                await slips.Quotations();
                Assert.Equal("Total Rs 30.00", slips.Total.Text);
                Shot(f, "entry-09b-quotation-converted");
                quoteBill = await Charge(cashier, await SaveSlip(slips), "30");
                Assert.Equal(45, Stock("B1"));
                f.Close();
                f2.Close();
                await Takings(owner, "09", 4, "227.60", "231.60", "15.00", 4);
            }, 30);

            // a customer added and edited, a pay later bill, and its settlement
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                var customers = new CustomersView(owner);
                var f = Host(customers);
                await customers.LoadData();
                Answer(("name", "Sunil Perera"), ("phone", "0771234567"), ("history", "1"));
                await customers.New();
                await Settled(customers);
                Select(customers.Customers, r => r.Text == "Sunil Perera");
                Answer(("name", "Sunil K Perera"), ("address", "12 Kandy Road"));
                await customers.Edit();
                await Settled(customers);
                Assert.Contains("Sunil K Perera", Rows(customers.Customers));
                Select(customers.Customers, r => r.Text == "Sunil K Perera");
                Answer(("credit", "1"), ("limit", "500"), ("tier", "silver"));
                await customers.OwnerSettings();
                await Settled(customers);
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM customers WHERE credit_allowed=1 AND credit_limit_cents=50000 AND tier='silver'"));
                Shot(f, "entry-10-customer-edited");

                var slips = new SlipView(assistant);
                var f2 = Host(slips);
                await Sell(slips, "AMX250", 3);
                var cashier = new CashierView(cashierApi);
                var f3 = Host(cashier);
                await cashier.RefreshShift();
                cashier.SlipNo.Text = await SaveSlip(slips);
                await cashier.LoadSlip();
                cashier.Customer.Box.Text = "0771234567";
                await cashier.Customer.Find();
                cashier.Method.SelectedItem = "credit";
                cashier.Other.Text = "45";
                Shot(f3, "entry-11-pay-later");
                await cashier.Pay();
                await Settled(cashier);
                creditBill = _printed.Last().Doc.Single(l => l.Barcode != null).Barcode;
                await BillDetails(owner, creditBill, "11b", "45.00");

                var accounts = new CustomerAccountsView(cashierApi);
                var f4 = Host(accounts);
                AsOfNow();
                await accounts.LoadData();
                Assert.Contains("45.00", Rows(accounts.Accounts));
                Select(accounts.Accounts, r => r.Text == "Sunil K Perera");
                Answer(("amount", "20"), ("method", "cash"));
                await accounts.TakePayment();
                await Settled(accounts);
                Assert.Contains("Still owed: Rs 25.00", _infos.Last());
                Assert.Contains("25.00", Rows(accounts.Accounts));
                Assert.Contains(creditBill, Rows(accounts.Entries));
                Assert.Contains("20.00", Rows(accounts.Entries));
                Shot(f4, "entry-11c-settled");

                await customers.LoadData();
                Select(customers.Customers, r => r.Text == "Sunil K Perera");
                await customers.LoadHistory(false);
                Assert.Contains(creditBill, Rows(customers.History));
                Shot(f, "entry-11d-customer-history");
                foreach (var open in new[] { f, f2, f3, f4 }) open.Close();
                await Takings(owner, "11", 5, "272.60", "276.60", "15.00", 5);
            }, 30);

            // damaged stock written off, and a stock count posted
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                var adjust = new StockAdjustmentView(owner);
                var f = Host(adjust);
                await adjust.LoadData();
                adjust.Search.Text = "PCM500";
                await adjust.Find();
                await Settled(adjust);
                Assert.Equal("80", adjust.Current.Text);
                adjust.Mode.SelectedItem = "Move to damaged";
                adjust.Reason.SelectedIndex = 1;
                adjust.Counted.Text = "3";
                await adjust.Save();
                Assert.Equal("77", adjust.Current.Text);
                Assert.Equal("3", adjust.Damaged.Text);
                Shot(f, "entry-12-moved-to-damaged");
                adjust.Mode.SelectedItem = "Write off damaged";
                adjust.Reason.SelectedIndex = 1;
                adjust.Counted.Text = "3";
                await adjust.Save();
                Assert.Equal("0", adjust.Damaged.Text);
                Assert.Equal(2, adjust.Recent.Items.Count);
                Shot(f, "entry-12b-written-off");

                var count = new StockCountView(owner);
                var f2 = Host(count);
                await count.LoadData();
                Answer(("name", "Shelf A"), ("scope", "Everything"));
                await count.NewCount();
                count.Search.Text = "PCM500";
                await count.Find();
                Select(count.Batches, r => r.SubItems[3].Text == "A1");
                count.Counted.Text = "75";
                await count.Save();
                await count.ToggleReview();
                Assert.Contains("|77|75|-2|", Rows(count.Differences));
                Shot(f2, "entry-13-count-review");
                await count.Post();
                await Settled(count);
                Assert.Equal(75, Stock("A1"));
                Shot(f2, "entry-13b-count-posted");

                var items = new ItemsView(owner);
                var f3 = Host(items);
                await items.LoadData();
                Assert.Contains("105", Row(items.List, items.List.Items.Cast<ListViewItem>().Single(r => r.SubItems.Cast<ListViewItem.ListViewSubItem>()
                    .Any(s => s.Text == "Paracetamol 500mg")).Text));          // 75 in A1 and 30 in A2
                Shot(f3, "entry-13c-items");
                foreach (var open in new[] { f, f2, f3 }) open.Close();
            }, 30);

            // a prescription, a dispense, and a bill that came back in full
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                var register = new PrescriptionView(pharmacist);
                var f = Host(register);
                Answer(("patient", "Nimali Silva"), ("age", "34"), ("doctor", "Dr Fernando"), ("slmc", "12345"));
                await register.New();
                await Settled(register);
                Select(register.Entries, r => true);
                await register.Open();
                Assert.Contains("Nimali Silva", _sheet.ToText());
                Shot(f, "entry-14-prescription");

                var dispense = new DispenseView(pharmacist);
                var f2 = Host(dispense);
                dispense.BillNo.Text = bill1;
                await dispense.LoadBill();
                Assert.True(dispense.DispenseButton.Enabled);
                Shot(f2, "entry-14b-dispense");
                await dispense.Dispense();
                Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills WHERE status='dispensed'"));

                var returns = new CreditNoteView(cashierApi);
                var f3 = Host(returns);
                returns.BillNo.Text = quoteBill;
                await returns.LoadBill();
                Select(returns.BillLines, r => true);
                Answer(("qty", "2"), ("stock", "1"));
                await returns.AddFromBill();
                returns.Reason.Text = "all back";
                await returns.Issue();

                dispense.BillNo.Text = quoteBill;
                await dispense.LoadBill();
                Assert.False(dispense.DispenseButton.Visible);
                Assert.Contains("ALL RETURNED", dispense.Info.Text);
                Shot(f2, "entry-14c-returned-in-full");

                AsOfNow();
                var bills = new BillsView(pharmacist);
                var f4 = Host(bills);
                bills.Filters.Current = "paid";
                await bills.LoadData();
                Assert.Equal(new[] { creditBill, heldBill, wholesaleBill }, bills.List.Items.Cast<ListViewItem>().Select(r => r.Text).ToArray());
                Shot(f4, "entry-14d-to-dispense");
                bills.Filters.Current = "";
                await bills.LoadData();
                Assert.Equal(5, bills.List.Items.Count);
                Shot(f4, "entry-14e-all-bills");
                foreach (var open in new[] { f, f2, f3, f4 }) open.Close();
                await Takings(owner, "14", 5, "272.60", "276.60", "45.00", 3);
            }, 30);

            // a person with several roles
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                var users = new UserView(owner);
                var f = Host(users);
                await users.LoadData();
                Answer(("username", "mala"), ("name", "Mala Jayasuriya"), ("pin", "2468"), ("role_cashier", "1"), ("role_pharmacist", "1"), ("role_preparer", "1"));
                await users.New();
                Assert.Contains("preparer, cashier, pharmacist", Row(users.Users, "mala"));
                Shot(f, "entry-15-user");
                var mala = new Api(_t.Url, "M1");
                await mala.Login("mala", "2468");
                var titles = MainForm.ViewsFor(mala).Select(v => v.Title).ToList();
                foreach (var title in new[] { "Slip", "Cashier", "Dispense", "Returns", "Suppliers", "Prescriptions" }) Assert.Contains(title, titles);
                Assert.DoesNotContain("Users", titles);
                var main = new MainForm(mala) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
                main.Show();
                for (int i = 0; i < 100; i++) await Task.Delay(5);
                Shot(main, "entry-15b-several-roles");
                main.Close();
                f.Close();
            }, 30);

            // the shift is closed and its slip printed
            Sta(async () =>
            {
                WindowsFormsSynchronizationContext.AutoInstall = false;      // pop-up forms would otherwise drop it
                var cashier = new CashierView(cashierApi);
                var f = Host(cashier);
                await cashier.RefreshShift();
                // float 1000 + cash 100 + 50 + 17.60 + 30 + settlement 20 - refund 15
                Answer(("counted", "1202.60"));
                await cashier.CloseShift();
                var slip = _printed.Last().Doc;
                Shot(slip, "entry-16-shift-close");
                Assert.Contains(slip, l => l.Left == "Bills" && l.Right == "5");
                Assert.Contains(slip, l => l.Left == "Opening cash" && l.Right == "1,000.00");
                Assert.Contains(slip, l => l.Left == "Refunds paid" && l.Right == "-15.00");
                Assert.Contains(slip, l => l.Left == "Expected in drawer" && l.Right == "1,202.60");
                Assert.Contains(slip, l => l.Left == "Variance" && l.Right == "0.00");
                Assert.Contains(slip, l => l.Left == "CARD Rs" && l.Right == "30.00");
                Assert.Contains("Variance: Rs 0.00", _infos.Last());
                Assert.Equal("No shift open", cashier.Shift.Text);
                Shot(f, "entry-16b-cashier-closed");
                f.Close();
            }, 30);

            Assert.Empty(_errors);
        }
    }
}
