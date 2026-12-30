using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.Linq;
using Madara.Shared;

namespace Madara.Client
{
    /// <summary>One printed line: text, a left/right pair, or a barcode.</summary>
    public class PrintLine
    {
        public string Left = "", Right, Barcode;
        public bool Bold, Center;
        public Color? Colour;       // screen preview only; the roll prints black
        public bool Rule;           // a dashed line across, for the screen preview
        public PrintLine() { }
        public PrintLine(string left, string right = null, bool bold = false, bool center = false)
        { Left = left; Right = right; Bold = bold; Center = center; }
    }

    /// <summary>Slip ticket, receipt and credit voucher for an 80 mm roll on the chosen (or default) printer.</summary>
    public static class Printing
    {
        public const int Width = 280;       // hundredths of an inch, the printable width of 80 mm paper

        /// <summary>Replaced in tests.</summary>
        public static Action<string, List<PrintLine>> Print = ToPrinter;

        public static List<PrintLine> Slip(SlipResponse slip)
        {
            var doc = new List<PrintLine>
            {
                new PrintLine("Madara Pharmacy", bold: true, center: true),
                new PrintLine("PAYMENT SLIP " + slip.SlipNo, bold: true, center: true),
                new PrintLine { Barcode = slip.SlipNo }
            };
            foreach (var l in slip.Lines)
            {
                doc.Add(new PrintLine(l.Name));
                doc.Add(new PrintLine($"  {l.Qty} x {Money.Format(l.UnitPriceCents)}", Money.Format(l.Qty * l.UnitPriceCents)));
            }
            doc.Add(new PrintLine("TOTAL Rs", Money.Format(slip.Lines.Sum(l => l.Qty * l.UnitPriceCents)), bold: true));
            doc.Add(new PrintLine("Pay before " + Fmt.Time(slip.ExpiresAt), center: true));
            return doc;
        }

        /// <summary>A reprint says so, so it cannot pass for a second sale.</summary>
        public static List<PrintLine> Receipt(BillDetail bill, bool copy = false)
        {
            var doc = new List<PrintLine>
            {
                new PrintLine(string.IsNullOrEmpty(bill.ReceiptHeader) ? "Madara Pharmacy" : bill.ReceiptHeader, bold: true, center: true),
                new PrintLine("Bill " + bill.BillNo, Fmt.Time(bill.PaidAt)),
                new PrintLine("Cashier: " + bill.Cashier),
                new PrintLine { Barcode = bill.BillNo }
            };
            if (copy) doc.Insert(1, new PrintLine("*** COPY ***", bold: true, center: true));
            if (bill.Status == "cancelled") doc.Insert(1, new PrintLine("*** CANCELLED ***", bold: true, center: true));
            foreach (var l in bill.Lines)
            {
                doc.Add(new PrintLine(l.Name));
                doc.Add(new PrintLine($"  {l.Qty} x {Money.Format(l.UnitPriceCents)}", Money.Format(l.LineTotalCents)));
            }
            doc.Add(new PrintLine("Gross", Money.Format(bill.GrossCents)));
            if (bill.DiscountCents > 0) doc.Add(new PrintLine("Discount", "-" + Money.Format(bill.DiscountCents)));
            doc.Add(new PrintLine("NET Rs", Money.Format(bill.NetCents), bold: true));
            foreach (var p in bill.Payments) doc.Add(new PrintLine("Paid " + p.Method, Money.Format(p.AmountCents)));
            if (bill.ChangeCents > 0) doc.Add(new PrintLine("Change", Money.Format(bill.ChangeCents)));
            if (!string.IsNullOrEmpty(bill.ReceiptFooter)) doc.Add(new PrintLine(bill.ReceiptFooter, center: true));
            return doc;
        }

        public static List<PrintLine> CreditVoucher(CreditNoteResponse note, string reason, string issuedBy) => new List<PrintLine>
        {
            new PrintLine("Madara Pharmacy", bold: true, center: true),
            new PrintLine("CREDIT NOTE " + note.CnNo, bold: true, center: true),
            new PrintLine { Barcode = note.CnNo },
            new PrintLine("Date", DateTime.Now.ToString("yyyy-MM-dd HH:mm")),
            new PrintLine("Issued by", issuedBy),
            new PrintLine("Reason: " + reason),
            new PrintLine("VALUE Rs", Money.Format(note.TotalCents), bold: true)
        };

        /// <summary>Draws the document and returns the height used.</summary>
        public static float Draw(Graphics g, IEnumerable<PrintLine> doc, int width = Width)
        {
            float y = 0;
            using (var normal = new Font("Arial", 8.5f))
            using (var bold = new Font("Arial", 9.5f, FontStyle.Bold))
            {
                foreach (var line in doc)
                {
                    if (line.Barcode != null) { y += DrawBarcode(g, line.Barcode, y); continue; }
                    if (line.Rule)
                    {
                        using (var dash = new Pen(Color.Silver) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash }) g.DrawLine(dash, 0, y + 4, width, y + 4);
                        y += 9;
                        continue;
                    }
                    var font = line.Bold ? bold : normal;
                    float rightWidth = line.Right == null ? 0 : g.MeasureString(line.Right, font).Width;
                    var format = new StringFormat { Alignment = line.Center ? StringAlignment.Center : StringAlignment.Near };
                    var size = g.MeasureString(line.Left, font, (int)(width - rightWidth), format);
                    var ink = line.Colour == null ? Brushes.Black : new SolidBrush(line.Colour.Value);
                    g.DrawString(line.Left, font, ink, new RectangleF(0, y, width - rightWidth, size.Height), format);
                    if (line.Right != null) g.DrawString(line.Right, font, ink, width - rightWidth, y);
                    if (line.Colour != null) ink.Dispose();
                    y += Math.Max(size.Height, font.GetHeight(g));
                }
            }
            return y;
        }

        private static float DrawBarcode(Graphics g, string text, float y)
        {
            const float narrow = 1.5f, height = 45;
            var runs = Code39.Encode(text).ToList();
            float x = Math.Max(0, (Width - runs.Sum(r => r.Width) * narrow) / 2);
            foreach (var run in runs)
            {
                if (run.Bar) g.FillRectangle(Brushes.Black, x, y + 4, run.Width * narrow, height);
                x += run.Width * narrow;
            }
            return height + 10;
        }

        public static List<PrintLine> TestPage(string printer) => new List<PrintLine>
        {
            new PrintLine("Madara Pharmacy", bold: true, center: true),
            new PrintLine("TEST PAGE", bold: true, center: true),
            new PrintLine { Barcode = "TEST-123" },
            new PrintLine("Printer: " + (printer == "" ? "Windows default" : printer)),
            new PrintLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm"))
        };

        private static void ToPrinter(string title, List<PrintLine> doc)
        {
            try
            {
                using (var pd = new PrintDocument { DocumentName = title, PrintController = new StandardPrintController() })
                {
                    // this counter's own printer, or the Windows default if it has been removed
                    string chosen = PrinterChoice.Load();
                    if (chosen != "" && new PrinterSettings { PrinterName = chosen }.IsValid) pd.PrinterSettings.PrinterName = chosen;
                    pd.DefaultPageSettings.Margins = new Margins(4, 4, 4, 4);
                    pd.PrintPage += (s, e) =>
                    {
                        e.Graphics.TranslateTransform(e.MarginBounds.Left, e.MarginBounds.Top);
                        Draw(e.Graphics, doc);
                    };
                    pd.Print();
                }
            }
            catch (Exception ex) when (ex is InvalidPrinterException || ex is System.ComponentModel.Win32Exception)
            {
                Ui.Error($"Could not print {title}: {ex.Message}\nThe record is saved; only the printout failed.");
            }
        }
    }
}
