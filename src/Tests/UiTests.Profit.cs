using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ClosedXML.Excel;
using Madara.Client;
using Madara.Client.Views;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void Profit_is_shown_highlighted_and_exported() => Sta(async () =>
        {
            Shop();
            var good = _t.Stock(qty: 20, price: 123456, cost: 100000);
            var low = _t.Stock(qty: 20, price: 123456, cost: 120000);
            var loss = _t.Stock(qty: 20, price: 123456, cost: 150000);
            await SellOneEach(good, low, loss);
            var reports = new ReportView(await SignIn("owner", "O1"));
            var f = Host(reports);
            await reports.LoadData();
            Assert.Equal("7.36", reports.GrossProfit.Text);
            Assert.Equal("0.1%", reports.Margin.Text);

            async System.Threading.Tasks.Task Open(string tab, int variant, string shot)
            {
                reports.Tabs.Current = tab;
                await reports.ShowTab();
                if (variant >= 0) reports.Variant.SelectedIndex = variant;
                Application.DoEvents();
                Shot(f, shot);
            }
            await Open("items", 1, "50-reports-top-by-profit");
            Assert.Equal("Medicine 1", reports.Table.Items[0].Text);
            Assert.Equal(ReportView.LossColour, reports.Table.Items[2].ForeColor);
            Assert.Equal(ReportView.LowColour, reports.Table.Items[1].ForeColor);
            await Open("profit", 0, "51-reports-profit-time");
            Assert.Equal(7, reports.Table.Items.Count);

            var file = Path.Combine(_t.DataDir, "profit.xlsx");
            ReportView.PickFile = _ => file;
            reports.Export("xlsx");
            using (var book = new XLWorkbook(file))
            {
                var sheet = book.Worksheets.Single();
                var tile = sheet.Column(1).CellsUsed().Single(c => c.GetString() == "Gross profit, Rs").CellRight();
                Assert.Equal(XLDataType.Number, tile.DataType);
                Assert.Equal(7.36m, tile.GetValue<decimal>());
                int head = HeaderRow(sheet, "Period");
                Assert.Equal(new[] { "Period", "Sales, Rs", "Cost, Rs", "Profit, Rs", "Margin %" }, Cells(sheet, head, 5));
                Assert.Equal(XLDataType.Number, sheet.Cell(head + 8, 4).DataType);
                Assert.Equal(7.36m, sheet.Cell(head + 8, 4).GetValue<decimal>());
            }
            var pdf = Path.Combine(_t.DataDir, "profit.pdf");
            ReportView.PickFile = _ => pdf;
            reports.Export("pdf");
            Assert.Contains("Gross profit, Rs: 7.36", ReadPdf(pdf).Text);

            await Open("profit", 1, "52-reports-profit-staff");
            Assert.Equal("cashier", reports.Table.Items[0].Text);

            f.ClientSize = new Size(784, 525);
            await Open("profit", 0, "53-reports-small-profit");
            await Open("items", 0, "54-reports-small-items-profit");
            await Open("", -1, "55-reports-small-tiles");
            foreach (var figure in new[] { reports.NetSales, reports.GrossProfit, reports.Margin })
                Assert.True(TextRenderer.MeasureText(figure.Text, figure.Font).Width <= figure.Width, figure.Text + " does not fit");

            var medicines = new MedicineSalesView(await SignIn("owner", "O1"));
            var m = Host(medicines);
            await medicines.LoadData();
            medicines.Sort.SelectedIndex = 3;
            await medicines.Pending;
            Application.DoEvents();
            Assert.Equal("Medicine 1", medicines.Table.Items[0].Text);
            Assert.Equal(ReportView.LossColour, medicines.Table.Items[2].ForeColor);
            Shot(m, "56-medicine-profit");
            m.ClientSize = new Size(784, 525);
            Application.DoEvents();
            Shot(m, "57-medicine-profit-small");
            Assert.Empty(_errors);
        });
    }
}
