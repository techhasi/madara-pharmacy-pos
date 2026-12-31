using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Keys, double presses, reconnecting and exports on the real screens.</summary>
    public sealed partial class UiTests
    {
        [Fact]
        public void Qa_F5_pressed_twice_saves_one_slip_and_one_bill_and_Esc_clears() => Sta(async () =>
        {
            _t.Stock(qty: 10, price: 2500, barcode: "4790001");
            var sale = new SlipView(await SignIn("assistant", "S1"));
            var f1 = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();
            sale.HandleKey(Keys.F5);
            sale.HandleKey(Keys.F5);
            await sale.Pending;
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM slips"));

            var cashier = new CashierView(await SignIn("cashier", "C1"));
            var f2 = Host(cashier);
            await OpenShift(await SignIn("cashier", "C1"));
            cashier.SlipNo.Text = "SL000001";
            await cashier.LoadSlip();
            Assert.True(cashier.HandleKey(Keys.Escape));
            Assert.Null(cashier.Slip);
            cashier.SlipNo.Text = "SL000001";
            await cashier.LoadSlip();
            cashier.Cash.Text = "25";
            cashier.HandleKey(Keys.F5);
            cashier.HandleKey(Keys.F5);
            await cashier.Pending;
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM bills"));
            Shot(f2, "qa-cashier-after-save");
            f1.Close();
            f2.Close();
            Assert.Empty(_errors);
        });

        [Fact]
        public void Qa_a_sale_is_not_lost_or_queued_while_the_service_is_away() => Sta(async () =>
        {
            _t.Stock(qty: 10, price: 2500, barcode: "4790001");
            var api = await SignIn("assistant", "S1");
            var sale = new SlipView(api);
            var f = Host(sale);
            sale.Search.Text = "4790001";
            await sale.ScanOrPick();

            _t.Stop();
            Assert.False(await api.Ping());
            sale.HandleKey(Keys.F5);
            await sale.Pending;
            Assert.NotEmpty(_errors);
            Assert.Single(sale.Lines);                          // still on screen

            _t.Restart();
            Assert.True(await api.Ping());
            bool ended = false;
            sale.SessionExpired += () => ended = true;
            // the real service forgets its tokens when it restarts; in one test process they have to be dropped by hand
            Madara.Service.TokenStore.RevokeUser((int)_t.Count("SELECT id FROM users WHERE username='assistant'"));
            sale.HandleKey(Keys.F5);
            await sale.Pending;
            Assert.True(ended);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM slips"));
            f.Close();
        });

        [Fact]
        public void Qa_the_login_form_tabs_from_name_to_PIN_to_button()
        {
            Sta(() =>
            {
                using (var form = new LoginForm(new ClientConfig()))
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new System.Drawing.Point(-4000, -4000);
                    form.Show();
                    var stops = new List<Control>();
                    Control at = form;
                    while ((at = form.GetNextControl(at, true)) != null)
                        if ((at is TextBox || at is Button) && at.TabStop) stops.Add(at);
                    Assert.IsType<TextBox>(stops[0]);
                    Assert.True(((TextBox)stops[1]).UseSystemPasswordChar);
                    Assert.Same(form.AcceptButton, stops[2]);
                    form.Close();
                }
                return System.Threading.Tasks.Task.CompletedTask;
            });
        }

        [Fact]
        public void Qa_exports_of_Sinhala_and_formula_like_names_are_safe()
        {
            string dir = string.IsNullOrEmpty(Shots) ? _t.DataDir : Shots;
            var doc = new ReportDocument
            {
                Title = "Medicine sales", Sheet = "Sales", Period = "TODAY", Filters = "", Shop = new ShopDto { Name = "Madara" },
                Columns = new[] { "Name", "Net" }, Right = new[] { false, true },
                Rows = new List<object[]>
                {
                    new object[] { QaSeed.Sinhala, new Cents(123456) },
                    new object[] { "=HYPERLINK(\"x\")", new Cents(-5) },
                    new object[] { QaSeed.LongName, new Cents(0) }
                }
            };
            foreach (var type in new[] { "csv", "xlsx", "pdf" })
            {
                string path = Path.Combine(dir, "qa-export." + type);
                Assert.True(ReportExport.Save(doc, path), type);
                Assert.True(new FileInfo(path).Length > 0);
            }
            var csv = File.ReadAllText(Path.Combine(dir, "qa-export.csv"));
            Assert.Contains(QaSeed.Sinhala, csv);
            Assert.Contains("'=HYPERLINK", csv);
            Assert.Contains("1234.56", csv);
            Assert.Contains("-0.05", csv);
        }
    }
}
