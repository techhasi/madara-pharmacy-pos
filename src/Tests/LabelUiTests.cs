using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Dosage labels. Part of UiTests so these never run beside other tests that answer pop-ups.</summary>
    public sealed partial class UiTests
    {
        private const string Sinhala = "\u0DB7\u0DCF\u0DC0\u0DD2\u0DAD\u0DCF\u0DA7 \u0DB4\u0DD9\u0DBB \u0DC4\u0DDC\u0DB3\u0DD2\u0DB1\u0DCA \u0DC3\u0DDC\u0DBD\u0DC0\u0DB1\u0DCA\u0DB1";

        private readonly List<(LabelData Data, LabelSize Size, int Copies)> _labels = new List<(LabelData, LabelSize, int)>();

        /// <summary>Captures printed labels and keeps this PC's choice in a throw-away folder.</summary>
        private async Task WithLabels(Func<Task> body)
        {
            var was = (LabelChoice.FilePath, Labels.Print, LabelDialog.Present, PrinterChoice.FilePath);
            var folder = Path.Combine(Path.GetTempPath(), "madara-label-" + Guid.NewGuid().ToString("N"));
            LabelChoice.FilePath = Path.Combine(folder, "label-printer.json");
            PrinterChoice.FilePath = Path.Combine(folder, "printer.txt");
            Labels.Print = (data, size, copies) => { _labels.Add((data, size, copies)); return true; };
            try { await body(); }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                (LabelChoice.FilePath, Labels.Print, LabelDialog.Present, PrinterChoice.FilePath) = was;
            }
        }

        private static LabelData Sample(string extra = "Shake well before use\r\nKeep out of reach of children") => new LabelData
        {
            ShopName = "Madara Pharmacy", Phone = "037-2281340", Medicine = "Amoxicillin Oral Suspension 125mg/5ml",
            Patient = "Nimal Perera", Amount = "5", Unit = "ml", Frequency = "3 times daily", Meals = "after meals", Days = "5",
            Instructions = extra, Date = "2026-12-30", BillNo = "B-20261230-0001"
        };

        /// <summary>Renders at label-printer resolution; returns the dark pixels so two renderings can be compared.</summary>
        private static int Picture(LabelData data, LabelSize size, string name, out LabelFit fit)
        {
            using (var bmp = Labels.Render(data, size, 203, out fit))
            {
                if (!string.IsNullOrEmpty(Shots)) bmp.Save(Path.Combine(Shots, name + ".png"), ImageFormat.Png);
                int ink = 0;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                        if (bmp.GetPixel(x, y).R < 128) ink = unchecked(ink * 31 + y * 4099 + x);
                return ink;
            }
        }

        [Fact]
        public void Every_label_size_holds_a_full_label()
        {
            foreach (var size in LabelSize.All)
            {
                Picture(Sample(), size, "label-" + size.Key, out var fit);
                Assert.True(fit.Fits, size.Name + " does not fit");
                Assert.True(fit.Bottom <= fit.Height - 5, size.Name + " is clipped at the bottom");
                if (size.Height > 0) Assert.Equal(size.Height, fit.Height);

                var drops = Sample("Discard 4 weeks after opening\r\nKeep out of reach of children");
                drops.Unit = "drops"; drops.Amount = "1"; drops.Side = "Both eyes";
                Picture(drops, size, "label-drops-" + size.Key, out fit);
                Assert.True(fit.Fits, size.Name + " does not fit the drops label");
            }
        }

        /// <summary>The job itself, not only the picture: one page with ink on it, at the label's own size.</summary>
        [Fact]
        public void The_test_label_print_job_is_one_drawn_page() => Sta(() => WithLabels(() =>
        {
            foreach (var size in LabelSize.All)
            {
                var pages = new System.Drawing.Printing.PreviewPrintController();
                using (var job = Labels.Document(Labels.TestLabel("Madara Pharmacy", "037-2281340"), size, 1))
                {
                    job.PrintController = pages;
                    job.Print();
                }
                var page = Assert.Single(pages.GetPreviewPageInfo());
                if (size.Height > 0) Assert.Equal(new Size(size.Width, size.Height), page.PhysicalSize);
                using (var drawn = new Bitmap(size.Width, size.Height > 0 ? size.Height : 140))
                using (var g = Graphics.FromImage(drawn))
                {
                    g.Clear(Color.White);
                    g.DrawImage(page.Image, 0, 0, drawn.Width, drawn.Height);
                    int ink = 0;
                    for (int y = 0; y < drawn.Height; y++)
                        for (int x = 0; x < drawn.Width; x++)
                            if (drawn.GetPixel(x, y).R < 128) ink++;
                    Assert.True(ink > 200, size.Name + " printed a blank page");
                }
            }
            return Task.CompletedTask;
        }));

        [Fact]
        public void A_cancelled_print_job_is_not_sent()
        {
            using (var job = new System.Drawing.Printing.PrintDocument())
            {
                job.BeginPrint += (s, e) => e.Cancel = true;        // as a closed Save box does: nothing reaches the printer
                Assert.False(Printing.Send(job));
                Assert.IsType<System.Drawing.Printing.StandardPrintController>(job.PrintController);
            }
        }

        [Fact]
        public void Nothing_is_called_printed_or_logged_when_the_printer_gets_nothing() => Sta(() => WithLabels(async () =>
        {
            Labels.Print = (data, size, copies) => false;
            var editor = new LabelEditor();
            editor.Medicine.Text = "Panadol";
            Assert.False(editor.PrintLabel());

            await SellOne();
            Printing.Print = (title, doc) => false;
            var view = new BillsView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            view.List.Items[0].Selected = true;
            await view.Reprint();
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='bill_reprint'"));
        }));

        [Fact]
        public void A_custom_label_size_is_kept_on_this_pc_and_printed_at_that_size() => Sta(() => WithLabels(() =>
        {
            Assert.Equal("50x30", new LabelChoice().Stock.Key);        // nothing set: the size as before
            new LabelChoice { Size = LabelSize.CustomKey, WidthMm = 58, HeightMm = 40 }.Save();
            var stock = LabelChoice.Load().Stock;
            Assert.Equal((228, 157), (stock.Width, stock.Height));
            using (var job = Labels.Document(Labels.TestLabel("Madara Pharmacy", ""), stock, 1))
                Assert.Equal((228, 157), (job.DefaultPageSettings.PaperSize.Width, job.DefaultPageSettings.PaperSize.Height));
            using (var editor = new LabelEditor()) Assert.Equal("Custom 58 x 40 mm", editor.Chosen.Name);
            new LabelChoice { Size = LabelSize.CustomKey, WidthMm = 5000, HeightMm = 40 }.Save();
            Assert.Equal("50x30", LabelChoice.Load().Stock.Key);
            return Task.CompletedTask;
        }));

        [Fact]
        public void Too_many_words_are_reported_not_cut_off()
        {
            var long_ = Sample(string.Join("\r\n", Enumerable.Repeat("Keep out of reach of children", 12)));
            Picture(long_, LabelSize.Find("50x25"), "label-too-long", out var fit);
            Assert.False(fit.Fits);
        }

        [Fact]
        public void Dose_wording_follows_what_was_entered()
        {
            Assert.Equal("5 ml  3 times daily", Sample().DoseLine);
            Assert.Equal("after meals, for 5 days", Sample().DetailLine);
            Assert.Equal("1 drop  at night", new LabelData { Amount = "1", Unit = "drops", Frequency = "at night" }.DoseLine);
            Assert.Equal("Apply  twice daily", new LabelData { Unit = "apply", Frequency = "twice daily" }.DoseLine);
            Assert.Equal("when needed", new LabelData { Unit = "ml", Frequency = "when needed" }.DoseLine);
            Assert.Equal("for 1 day", new LabelData { Days = "1" }.DetailLine);
        }

        [Fact]
        public void Sinhala_phrases_are_shaped_on_the_label()
        {
            Assert.Equal("Segoe UI", Labels.FontFor("Shake well"));
            Assert.Contains(Labels.FontFor(Sinhala), new[] { "Iskoola Pota", "Nirmala UI" });
            var size = LabelSize.Find("60x40");
            int one = Picture(Sample(Sinhala), size, "label-sinhala", out var fit);
            Assert.True(fit.Fits);
            // missing glyphs would be identical boxes whatever the letters
            var other = new string(Sinhala.Select(c => c == '\u0DB4' ? '\u0D9C' : c).ToArray());
            Assert.NotEqual(one, Picture(Sample(other), size, "label-sinhala-2", out _));
            Picture(Sample(Sinhala), LabelSize.Default, "label-sinhala-50x30", out fit);
            Assert.True(fit.Fits);
        }

        [Fact]
        public void Logo_prints_in_black_and_white()
        {
            var bmp = (Bitmap)Brand.Mark;
            var colours = new HashSet<int>();
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++) colours.Add(bmp.GetPixel(x, y).ToArgb());
            Assert.Equal(new[] { Color.Black.ToArgb(), Color.White.ToArgb() }.OrderBy(c => c), colours.OrderBy(c => c));
            Assert.Equal(Color.White.ToArgb(), bmp.GetPixel(0, 0).ToArgb());
            Assert.NotNull(Brand.AppIcon);
            if (!string.IsNullOrEmpty(Shots)) bmp.Save(Path.Combine(Shots, "logo-print.png"), ImageFormat.Png);
        }

        [Fact]
        public void The_logo_stands_in_for_the_shop_name_on_printouts()
        {
            bool Named(List<PrintLine> doc) => doc.Any(l => l.Left == "Madara Pharmacy");
            var bill = new BillDetail { BillNo = "BL000001", ReceiptHeader = "Madara Pharmacy", Shop = new ShopDto { Name = "Madara Pharmacy" } };
            Assert.False(Named(Printing.Receipt(bill)));
            Assert.False(Named(Printing.Slip(new SlipResponse { SlipNo = "SL000001" })));
            Assert.False(Named(Printing.CreditVoucher(new CreditNoteResponse { CnNo = "CN000001" }, "returned", "owner")));
            bill.ReceiptHeader = "Open every day";
            Assert.Contains(Printing.Receipt(bill), l => l.Left == "Open every day");
        }

        /// <summary>Shows the pop-up off screen, lets the test work on it, and closes it.</summary>
        private void OnDialog(Action<LabelDialog> work) => LabelDialog.Present = d =>
        {
            d.StartPosition = FormStartPosition.Manual;
            d.Location = new Point(-4000, -4000);
            d.Show();
            Application.DoEvents();
            work(d);
            d.Close();
        };

        [Fact]
        public void Label_from_a_bill_line_on_the_dispense_screen() => Sta(() => WithLabels(async () =>
        {
            var x = _t.Stock(qty: 10, price: 2550);
            var owner = await SignIn("owner", "O1");
            await owner.Put<Newtonsoft.Json.Linq.JObject>("settings/shop_phone", new UpdateSettingRequest { Value = "037-2281340" });
            var assistant = await SignIn("assistant", "A1");
            var cashier = await SignIn("cashier", "C1");
            await OpenShift(cashier);
            var slip = await assistant.Post<SlipResponse>("slips", new CreateSlipRequest
            { Lines = { new SlipLineRequest { ItemId = x.Item, BatchId = x.Batch, Qty = 2, UnitPriceCents = 2550 } } });
            var bill = await cashier.Post<BillResponse>("bills", new CreateBillRequest
            { SlipId = slip.Id, Type = "retail", Payments = { new PaymentRequest { Method = "cash", AmountCents = 5100 } } });

            var view = new DispenseView(await SignIn("pharmacist", "P1"));
            var form = Host(view);
            view.BillNo.Text = bill.BillNo;
            await view.LoadBill();
            Assert.False(view.LabelButton.Enabled);
            view.Lines.Items[0].Selected = true;
            Application.DoEvents();
            Assert.True(view.LabelButton.Enabled);
            Shot(form, "label-dispense");

            string medicine = view.Bill.Lines[0].Name;
            OnDialog(d =>
            {
                var e = d.Editor;
                Assert.Equal(medicine, e.Medicine.Text);
                Assert.Equal(bill.BillNo, e.BillNo.Text);
                e.Template("ml");
                Assert.Contains("Shake well before use", e.Instructions.Text);
                e.Patient.Text = "Nimal Perera";
                e.Amount.Text = "5";
                e.Frequency.Text = "3 times daily";
                e.Meals.Text = "after meals";
                e.Days.Text = "five";
                Assert.False(e.PrintLabel());
                e.Days.Text = "5";
                e.AddPhrase("Keep in a cool place");
                e.Copies.Value = 2;
                Shot(d, "label-dialog-dispense");
                Assert.True(e.PrintLabel());
            });
            await view.PrintLabel();

            var label = Assert.Single(_labels);
            Assert.Equal("50x30", label.Size.Key);
            Assert.Equal(2, label.Copies);
            Assert.Equal("5 ml  3 times daily", label.Data.DoseLine);
            Assert.Equal("037-2281340", label.Data.Phone);
            Picture(label.Data, label.Size, "label-from-dispense", out var fit);
            Assert.True(fit.Fits);
            // the patient's name is printed and nowhere kept
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM audit_log WHERE new_json LIKE '%Nimal Perera%' OR old_json LIKE '%Nimal Perera%'"));
            Assert.Equal("Days must be a whole number.", Assert.Single(_errors));
        }));

        [Fact]
        public void Label_from_the_product_list() => Sta(() => WithLabels(async () =>
        {
            _t.Stock(qty: 10);
            var view = new ItemsView(await SignIn("pharmacist", "P1"));
            var form = Host(view);
            await view.LoadData();
            view.List.Items[0].Selected = true;
            Shot(form, "label-products");
            string medicine = view.List.Items[0].SubItems[1].Text;
            OnDialog(d =>
            {
                Assert.Equal(medicine, d.Editor.Medicine.Text);
                Assert.Equal("", d.Editor.BillNo.Text);
                d.Editor.Template("drops");
                Assert.True(d.Editor.Side.Enabled);
                d.Editor.Amount.Text = "2";
                d.Editor.Side.Text = "Left eye";
                d.Editor.Frequency.Text = "every 6 hours";
                Shot(d, "label-dialog-products");
                Assert.True(d.Editor.PrintLabel());
            });
            await view.PrintLabel();
            Assert.Equal("2 drops  every 6 hours", Assert.Single(_labels).Data.DoseLine);
            Assert.Equal("Left eye", _labels[0].Data.Side);
            Assert.Empty(_errors);
        }));

        [Fact]
        public void Labels_screen_searches_and_uses_the_owners_phrases() => Sta(() => WithLabels(async () =>
        {
            _t.Stock(qty: 10);
            var owner = await SignIn("owner", "O1");
            await owner.Put<Newtonsoft.Json.Linq.JObject>("settings/label_syrup_instructions", new UpdateSettingRequest { Value = Sinhala });

            var view = new LabelView(await SignIn("assistant", "A1"));
            var form = Host(view);
            await view.LoadData();
            view.Search.Text = _t.Sql(c => Madara.Service.Db.Text(c, "SELECT name FROM items LIMIT 1"));
            await view.Find();
            view.Items.Items[0].Selected = true;
            Application.DoEvents();
            Assert.Equal(view.Items.Items[0].Text, view.Editor.Medicine.Text);
            view.Editor.Template("ml");
            Assert.Equal(Sinhala, view.Editor.Instructions.Text);
            view.Editor.Amount.Text = "5";
            view.Editor.Frequency.Text = "twice daily";
            Shot(form, "label-screen");
            form.ClientSize = new Size(784, 525);
            Shot(form, "label-screen-small");
            Assert.True(view.Editor.PrintLabel());
            Assert.Equal(Sinhala, Assert.Single(_labels).Data.Instructions);
            Assert.Empty(_errors);
        }));

        [Fact]
        public void Label_printer_and_size_are_saved_on_this_pc() => Sta(() => WithLabels(async () =>
        {
            var settings = new SettingsView(await SignIn("owner", "O1"));
            var form = Host(settings);
            await settings.LoadData();
            settings.Sections.Single(b => b.Text == "Labels").PerformClick();
            Assert.Equal(6, settings.Settings.Items.Count);
            Assert.Equal(10, settings.Inputs["label_frequencies"].Lines.Length);
            Shot(form, "label-settings");

            settings.Sections.Single(b => b.Text == "Printer").PerformClick();
            settings.LabelSizes.SelectedItem = LabelSize.Find("60x40");
            if (settings.LabelPrinters.Items.Count > 1) settings.LabelPrinters.SelectedIndex = 1;
            string printer = settings.LabelPrinters.SelectedIndex > 0 ? (string)settings.LabelPrinters.SelectedItem : "";
            Shot(form, "label-settings-printer");
            await settings.Save();
            var saved = LabelChoice.Load();
            Assert.Equal("60x40", saved.Size);
            Assert.Equal(printer, saved.Printer);
            Assert.Equal("", PrinterChoice.Load());        // the receipt printer is a separate choice

            Find<FlatButton>(settings).Single(b => b.Text == "Print test label").PerformClick();
            Assert.Equal("60x40", Assert.Single(_labels).Size.Key);
            Assert.Empty(_printed);
            Assert.Empty(_errors);
        }));
    }
}
