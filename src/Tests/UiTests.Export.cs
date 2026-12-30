using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using ClosedXML.Excel;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using PdfSharp.Pdf.IO;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        private static readonly string Samples = Path.Combine(Path.GetTempPath(), "madara-shots-export");

        /// <summary>Every word drawn on the pages, from the content streams.</summary>
        private static (int Pages, string Text, bool Landscape) ReadPdf(string path)
        {
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(File.ReadAllBytes(path), 0, 5));
            var words = new StringBuilder();
            using (var pdf = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
            {
                foreach (var page in pdf.Pages)
                    for (int i = 0; i < page.Contents.Elements.Count; i++)
                    {
                        var stream = page.Contents.Elements.GetDictionary(i).Stream;
                        stream.TryUnfilter();
                        var content = Encoding.GetEncoding(1252).GetString(stream.Value);
                        foreach (Match m in Regex.Matches(content, @"\(((?:\\.|[^\\)])*)\)\s*Tj"))
                            words.Append(Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1")).Append(' ');
                    }
                var first = pdf.Pages[0];
                // words are drawn one by one, and a date as its hyphenated pieces
                return (pdf.PageCount, Regex.Replace(words.ToString(), @"\s+", " ").Replace("- ", "-"), first.Width.Point > first.Height.Point);
            }
        }

        private static List<string> Cells(IXLWorksheet sheet, int row, int columns)
            => Enumerable.Range(1, columns).Select(c => sheet.Cell(row, c).GetString()).ToList();

        private static int HeaderRow(IXLWorksheet sheet, string first)
            => sheet.Column(1).CellsUsed().First(c => c.GetString() == first).Address.RowNumber;

        private void Shop()
            => _t.Sql("UPDATE settings SET value=CASE key WHEN 'shop_name' THEN 'Madara Pharmacy' WHEN 'shop_address' THEN 'No. 19, Hettipola Road' " +
                      "WHEN 'shop_phone' THEN '0372281340' ELSE 'madara@example.com' END WHERE key IN ('shop_name','shop_address','shop_phone','shop_email')");

        private async System.Threading.Tasks.Task SellOneEach(params (int Item, int Batch)[] stock)
        {
            var cashier = await SignIn("cashier", "C1");
            var assistant = await SignIn("assistant", "A1");
            await OpenShift(cashier);
            foreach (var s in stock)
            {
                var slip = await assistant.Post<SlipResponse>("slips", new CreateSlipRequest
                { Lines = { new SlipLineRequest { ItemId = s.Item, BatchId = s.Batch, Qty = 2, UnitPriceCents = 123456 } } });
                await cashier.Post<BillResponse>("bills", new CreateBillRequest
                { SlipId = slip.Id, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = 246912 } } });
            }
        }

        [Fact]
        public void Every_report_tab_exports_to_excel_pdf_and_csv() => Sta(async () =>
        {
            Shop();
            var a = _t.Stock(qty: 20, price: 123456);
            _t.Sql($"UPDATE items SET name='=Formula tablets' WHERE id={a.Item}");
            await SellOneEach(a);
            var reports = new ReportView(await SignIn("owner", "O1"));
            Host(reports);
            await reports.LoadData();
            Directory.CreateDirectory(Samples);

            var tabs = new[] { ("", "SALES REPORT"), ("method", "PAYMENT METHOD REPORT"), ("staff", "STAFF SALES REPORT"),
                               ("items", "TOP ITEMS REPORT"), ("stock", "STOCK EXPIRY REPORT"), ("day", "DAILY SUMMARY REPORT") };
            foreach (var (tab, title) in tabs)
            {
                reports.Tabs.Current = tab;
                await reports.ShowTab();
                Application.DoEvents();
                foreach (var type in new[] { "xlsx", "pdf", "csv" })
                {
                    var file = Path.Combine(Samples, (tab == "" ? "sales" : tab) + "." + type);
                    string offered = null;
                    ReportView.PickFile = name => { offered = name; return file; };
                    File.Delete(file);
                    reports.Export(type);
                    Assert.EndsWith("." + type, offered);
                    Assert.True(File.Exists(file), file);
                }
                var pdf = ReadPdf(Path.Combine(Samples, (tab == "" ? "sales" : tab) + ".pdf"));
                Assert.Equal(1, pdf.Pages);
                foreach (var expected in new[] { "MADARA PHARMACY", title, "No. 19, Hettipola Road", "TP: 0372281340", "madara@example.com", "Printed On", "Page 1 of 1" })
                    Assert.Contains(expected, pdf.Text);
                using (var book = new XLWorkbook(Path.Combine(Samples, (tab == "" ? "sales" : tab) + ".xlsx")))
                {
                    var sheet = book.Worksheets.Single();
                    Assert.Equal("MADARA PHARMACY", sheet.Cell(1, 1).GetString());
                    Assert.Contains(sheet.Column(1).CellsUsed(), c => c.GetString() == title);
                }
            }

            var today = DateTime.Today.ToString("dd-MMM-yy", System.Globalization.CultureInfo.InvariantCulture);
            using (var book = new XLWorkbook(Path.Combine(Samples, "staff.xlsx")))
            {
                var sheet = book.Worksheets.Single();
                Assert.Equal("Staff Sales Report", sheet.Name);
                int head = HeaderRow(sheet, "Staff");
                Assert.Equal(new[] { "Staff", "Bills", "Gross, Rs", "Discount, Rs", "Net, Rs", "Average, Rs", "Returns, Rs" }, Cells(sheet, head, 7));
                Assert.True(sheet.Cell(head, 1).Style.Font.Bold);
                Assert.Equal(head, sheet.SheetView.SplitRow);
                Assert.Equal("cashier", sheet.Cell(head + 1, 1).GetString());
                Assert.Equal(XLDataType.Number, sheet.Cell(head + 1, 5).DataType);
                Assert.Equal(2469.12m, sheet.Cell(head + 1, 5).GetValue<decimal>());
                Assert.Equal("#,##0.00", sheet.Cell(head + 1, 5).Style.NumberFormat.Format);
                Assert.Equal("Total", sheet.Cell(head + 2, 1).GetString());
                Assert.Equal(2469.12m, sheet.Cell(head + 2, 5).GetValue<decimal>());
            }
            using (var book = new XLWorkbook(Path.Combine(Samples, "items.xlsx")))
            {
                var sheet = book.Worksheets.Single();
                var name = sheet.Cell(HeaderRow(sheet, "Item") + 1, 1);
                Assert.Equal("=Formula tablets", name.GetString());
                Assert.False(name.HasFormula);
                Assert.True(name.Style.IncludeQuotePrefix);
            }
            Assert.Contains("'=Formula tablets,2,", File.ReadAllText(Path.Combine(Samples, "items.csv")));
            var summary = ReadPdf(Path.Combine(Samples, "daily-summary.pdf".Replace("daily-summary", "day")));
            Assert.Contains($"FROM {today} TO {today}", summary.Text);
            Assert.Contains("2,469.12", summary.Text);
            Assert.Contains("AS AT " + today, ReadPdf(Path.Combine(Samples, "stock.pdf")).Text);

            // with the chart the PDF is bigger, and still one file
            reports.Tabs.Current = "";
            await reports.ShowTab();
            var plain = new FileInfo(Path.Combine(Samples, "sales.pdf")).Length;
            var withChart = Path.Combine(Samples, "sales-with-chart.pdf");
            ReportView.PickFile = _ => withChart;
            reports.IncludeChart = true;
            reports.Export("pdf");
            Assert.True(new FileInfo(withChart).Length > plain + 2000);
            Assert.Empty(_errors);

            // open in Excel, so it cannot be replaced
            var busy = Path.Combine(Samples, "busy.xlsx");
            using (File.Open(busy, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                ReportView.PickFile = _ => busy;
                reports.Export("xlsx");
            }
            Assert.StartsWith("Could not save the file", Assert.Single(_errors));
            File.Delete(busy);
        });

        [Fact]
        public void Medicine_report_and_its_pivot_export_to_excel_and_pdf() => Sta(async () =>
        {
            Shop();
            var stock = Enumerable.Range(0, 3).Select(i => _t.Stock(qty: 20, price: 123456)).ToArray();
            // unsold ones are listed too, enough of them to need a second page
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<67)
                     INSERT INTO items(code,name,unit_name,pack_size) SELECT printf('X%03d',i), printf('Unsold %03d',i), 'tablet', 1 FROM n");
            await SellOneEach(stock);
            var view = new MedicineSalesView(await SignIn("owner", "O1"));
            Host(view);
            view.Period.SelectedIndex = 5;
            await view.Pending;
            view.From.Value = DateTime.Today.AddDays(-30);
            await view.Pending;
            await view.LoadData();
            Directory.CreateDirectory(Samples);

            async System.Threading.Tasks.Task<string> Save(string file, bool pivot)
            {
                var path = Path.Combine(Samples, file);
                File.Delete(path);
                ReportView.PickFile = _ => path;
                if (pivot) await view.ExportPivot(); else await view.ExportTable();
                return path;
            }

            using (var book = new XLWorkbook(await Save("medicines.xlsx", pivot: false)))
            {
                var sheet = book.Worksheets.Single();
                int head = HeaderRow(sheet, "Code");
                Assert.Equal(new[] { "Code", "Medicine", "Generic name", "Manufacturer", "Units", "Returned", "Net, Rs" }, Cells(sheet, head, 7));
                Assert.Equal("Medicine 1", sheet.Cell(head + 1, 2).GetString());
                Assert.Equal(XLDataType.Number, sheet.Cell(head + 1, 5).DataType);
                Assert.Equal(2, sheet.Cell(head + 1, 5).GetValue<int>());
                Assert.Equal(2469.12m, sheet.Cell(head + 1, 7).GetValue<decimal>());
                Assert.Equal("Total", sheet.Cell(head + 71, 1).GetString());
                Assert.Equal(6, sheet.Cell(head + 71, 5).GetValue<int>());
                Assert.Equal(7407.36m, sheet.Cell(head + 71, 7).GetValue<decimal>());
            }
            var table = ReadPdf(await Save("medicines.pdf", pivot: false));
            Assert.True(table.Landscape);
            Assert.True(table.Pages > 1);
            foreach (var expected in new[] { "MADARA PHARMACY", "MEDICINE SALES REPORT", "Staff: All staff", "Show: All", "7,407.36", $"Page {table.Pages} of {table.Pages}" })
                Assert.Contains(expected, table.Text);
            // the header is on every page
            Assert.Equal(table.Pages, Regex.Matches(table.Text, "MADARA PHARMACY").Count);

            using (var book = new XLWorkbook(await Save("medicines-by-day.xlsx", pivot: true)))
            {
                var sheet = book.Worksheets.Single();
                int head = HeaderRow(sheet, "Code");
                Assert.Equal(2 + 31 + 1, sheet.Row(head).CellsUsed().Count());
                Assert.Equal(DateTime.Today.ToString("yyyy-MM-dd"), sheet.Cell(head, 33).GetString());
                Assert.Equal(XLDataType.Number, sheet.Cell(head + 1, 33).DataType);
                Assert.Equal(6, sheet.Cell(head + 71, 34).GetValue<int>());
            }
            var pivot = ReadPdf(await Save("medicines-by-day.pdf", pivot: true));
            Assert.True(pivot.Landscape);
            Assert.Contains("MEDICINE UNITS BY DAY REPORT", pivot.Text);
            Assert.Contains("Total", pivot.Text);
            Assert.Empty(_errors);
        });
    }
}
