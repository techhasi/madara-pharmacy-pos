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
        public Image Image;         // centred, ImageWidth wide
        public bool Bold, Center;
        public bool Big;            // large and bold, for the order number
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

        private const int ImageWidth = 177; // 45 mm

        /// <summary>Replaced in tests.</summary>
        public static Func<string, List<PrintLine>, bool> Print = ToPrinter;

        /// <summary>Set when the printer refused the last page.</summary>
        internal static bool Failed;

        /// <summary>False, with the reason already shown, when the page did not go to the printer.</summary>
        internal static bool TryPrint(string title, List<PrintLine> doc)
        {
            Failed = false;
            bool sent = Print(title, doc);      // false when cancelled, as when the PDF Save box is closed
            return sent && !Failed;
        }

        public static List<PrintLine> Slip(SlipResponse slip)
        {
            var doc = new List<PrintLine>
            {
                LogoLine(),
                new PrintLine("PAYMENT SLIP " + slip.SlipNo, bold: true, center: true),
                new PrintLine { Barcode = slip.SlipNo }
            };
            if (slip.Wholesale) doc.AddRange(Wholesale("WHOLESALE", slip.BuyerName));
            foreach (var l in slip.Lines)
            {
                doc.Add(new PrintLine(l.Name));
                doc.Add(new PrintLine($"  {l.Qty} x {Money.Format(l.UnitPriceCents)}", Money.Format(l.Qty * l.UnitPriceCents)));
            }
            doc.Add(new PrintLine("TOTAL Rs", Money.Format(slip.Lines.Sum(l => l.Qty * l.UnitPriceCents)), bold: true));
            doc.Add(new PrintLine("Pay before " + Fmt.Time(slip.ExpiresAt), center: true));
            return doc;
        }

        public static PrintLine LogoLine() => new PrintLine { Image = Brand.Print };

        /// <summary>Address, telephone and email, each only when the owner has filled it in.</summary>
        public static IEnumerable<PrintLine> ShopLines(ShopDto shop)
        {
            if (!string.IsNullOrWhiteSpace(shop?.Address)) yield return new PrintLine(shop.Address, center: true);
            if (!string.IsNullOrWhiteSpace(shop?.Phone)) yield return new PrintLine("Tel: " + shop.Phone, center: true);
            if (!string.IsNullOrWhiteSpace(shop?.Email)) yield return new PrintLine(shop.Email, center: true);
        }

        public static string Pieces(int count) => count == 1 ? "1 piece" : count + " pieces";

        /// <summary>A reprint says so, so it cannot pass for a second sale.</summary>
        public static List<PrintLine> Receipt(BillDetail bill, bool copy = false)
        {
            var doc = new List<PrintLine> { LogoLine() };
            // the logo already carries the shop's name; only a heading that says something else is printed
            string heading = bill.ReceiptHeader?.Trim() ?? "";
            bool Same(string name) => string.Equals(heading, name?.Trim(), StringComparison.OrdinalIgnoreCase);
            if (heading != "" && !Same("Madara Pharmacy") && !Same(bill.Shop?.Name))
                doc.Add(new PrintLine(heading, bold: true, center: true));
            doc.AddRange(ShopLines(bill.Shop));
            if (bill.Status == "cancelled") doc.Add(new PrintLine("*** CANCELLED ***", bold: true, center: true));
            if (copy) doc.Add(new PrintLine("*** COPY ***", bold: true, center: true));
            if (bill.OrderNo != null) doc.Add(new PrintLine("Order no " + bill.OrderNo, center: true) { Big = true });
            doc.Add(new PrintLine("Invoice no " + bill.BillNo, Fmt.Time(bill.PaidAt)));
            doc.Add(new PrintLine("Cashier: " + bill.Cashier));
            if (!string.IsNullOrEmpty(bill.CustomerName)) doc.Add(new PrintLine("Customer: " + bill.CustomerName));
            if (bill.Type == "wholesale") doc.AddRange(Wholesale("WHOLESALE INVOICE", bill.BuyerName));
            doc.Add(new PrintLine { Rule = true });
            foreach (var l in bill.Lines)
            {
                doc.Add(new PrintLine(l.Name));
                doc.Add(new PrintLine($"  {l.Qty} x {Money.Format(l.UnitPriceCents)}", Money.Format(l.LineTotalCents)));
            }
            doc.Add(new PrintLine { Rule = true });
            doc.Add(new PrintLine("Gross", Money.Format(bill.GrossCents)));
            if (bill.DiscountCents > 0) doc.Add(new PrintLine("Discount", "-" + Money.Format(bill.DiscountCents)));
            doc.Add(new PrintLine("NET Rs", Money.Format(bill.NetCents), bold: true));
            foreach (var p in bill.Payments)
                doc.Add(new PrintLine("Paid " + Method(p) + (p.Method == "credit" && bill.CustomerId == null ? " (no account)" : ""), Money.Format(p.AmountCents)));
            if (bill.ChangeCents > 0) doc.Add(new PrintLine("Change", Money.Format(bill.ChangeCents)));
            doc.Add(new PrintLine(Pieces(bill.Lines.Sum(l => l.Qty)), center: true));
            long saved = GrnMath.Saved(bill.Lines.Select(l => (l.MrpCents, l.UnitPriceCents, l.Qty)), bill.DiscountCents);
            if (saved > 0)
                doc.Add(new PrintLine("You saved Rs " + Money.Format(saved), center: true) { Big = true });
            if (!string.IsNullOrEmpty(bill.ReceiptFooter)) doc.Add(new PrintLine(bill.ReceiptFooter, center: true));
            doc.Add(new PrintLine { Barcode = bill.BillNo });
            doc.Add(new PrintLine("*" + bill.BillNo + "*", center: true));
            return doc;
        }

        /// <summary>A card payment names its company.</summary>
        public static string Method(PaymentRequest p)
            => p.Method == "credit" ? "pay later" : string.IsNullOrEmpty(p.CardCompany) ? p.Method : $"{p.Method} ({p.CardCompany})";

        /// <summary>The drawer at the end of a shift, with the card takings of each card company.</summary>
        public static List<PrintLine> ShiftClose(ShiftCloseResponse s)
        {
            var doc = new List<PrintLine>
            {
                LogoLine(),
                new PrintLine("SHIFT CLOSE", bold: true, center: true),
                new PrintLine("Cashier: " + s.Cashier),
                new PrintLine("Opened", Fmt.Time(s.OpenedAt)),
                new PrintLine("Closed", Fmt.Time(s.ClosedAt)),
                new PrintLine("Bills", s.Bills.ToString()),
                new PrintLine { Rule = true },
                new PrintLine("Opening cash", Money.Format(s.OpeningCashCents)),
                new PrintLine("Cash sales", Money.Format(s.CashInCents)),
                // signed, so the lines from opening cash down add up to the expected figure
                new PrintLine("Refunds paid", Money.Format(-s.RefundsCents)),
                new PrintLine("Paid in", Money.Format(s.PaidInCents)),
                new PrintLine("Paid out", Money.Format(-s.PaidOutCents)),
                new PrintLine("Petty cash", Money.Format(-s.PettyCents)),
                new PrintLine("Expenses", Money.Format(-s.ExpenseCents)),
                new PrintLine("Supplier bills paid", Money.Format(-s.SupplierBillsCents)),
                new PrintLine("Expected in drawer", Money.Format(s.ExpectedCashCents), bold: true),
                new PrintLine("Counted", Money.Format(s.CountedCashCents)),
                new PrintLine("Variance", Money.Format(s.VarianceCents), bold: true),
                new PrintLine { Rule = true },
                new PrintLine("CARD Rs", Money.Format(s.CardInCents), bold: true)
            };
            foreach (var c in s.Cards) doc.Add(new PrintLine($"  {c.Company} ({c.Bills})", Money.Format(c.AmountCents)));
            return doc;
        }

        private static IEnumerable<PrintLine> Wholesale(string title, string buyer)
        {
            yield return new PrintLine(title, bold: true, center: true);
            yield return new PrintLine("Buyer: " + buyer);
        }

        /// <summary>A price quote on the receipt roll. It is not a bill and nothing is reserved for it.</summary>
        public static List<PrintLine> Quotation(QuotationDto quote, ShopDto shop)
        {
            var doc = new List<PrintLine> { LogoLine() };
            doc.AddRange(ShopLines(shop));
            doc.Add(new PrintLine("Quotation \u2014 not a bill", bold: true, center: true));
            doc.Add(new PrintLine("Quote no " + quote.QuoteNo, Fmt.Time(quote.CreatedAt)));
            if (quote.Wholesale) doc.AddRange(Wholesale("WHOLESALE PRICES", quote.BuyerName));
            doc.Add(new PrintLine { Rule = true });
            foreach (var l in quote.Lines)
            {
                doc.Add(new PrintLine(l.Name));
                doc.Add(new PrintLine($"  {l.Qty} x {Money.Format(l.UnitPriceCents)}", Money.Format(l.LineTotalCents)));
            }
            doc.Add(new PrintLine { Rule = true });
            doc.Add(new PrintLine("TOTAL Rs", Money.Format(quote.TotalCents), bold: true));
            doc.Add(new PrintLine("Valid until " + quote.ValidUntil, center: true));
            return doc;
        }

        public static List<PrintLine> CreditVoucher(CreditNoteResponse note, string reason, string issuedBy) => new List<PrintLine>
        {
            LogoLine(),
            new PrintLine("CREDIT NOTE " + note.CnNo, bold: true, center: true),
            new PrintLine { Barcode = note.CnNo },
            new PrintLine("Date", DateTime.Now.ToString("yyyy-MM-dd HH:mm")),
            new PrintLine("Issued by", issuedBy),
            new PrintLine("Reason: " + reason),
            new PrintLine("VALUE Rs", Money.Format(note.TotalCents), bold: true)
        };

        /// <summary>Goes back to the supplier with the goods; the value is credited against what the shop owes.</summary>
        /// <summary>The number to write on the supplier's invoice.</summary>
        public static List<PrintLine> GrnSlip(int grn, string supplier, string invoiceNo, string invoiceDate, long netCents, ShopDto shop,
                                              long vatCents = 0, string paidBy = null)
        {
            var doc = new List<PrintLine> { LogoLine() };
            doc.AddRange(ShopLines(shop));
            doc.Add(new PrintLine("GOODS RECEIVED", bold: true, center: true));
            doc.Add(new PrintLine("GRN " + grn, center: true) { Big = true });
            doc.Add(new PrintLine(supplier));
            doc.Add(new PrintLine("Invoice " + invoiceNo, invoiceDate));
            if (vatCents != 0) doc.Add(new PrintLine("Includes VAT Rs", Money.Format(vatCents)));
            doc.Add(new PrintLine("Invoice Rs", Money.Format(netCents), bold: true));
            if (paidBy != null) doc.Add(new PrintLine("PAID by " + paidBy, bold: true));
            return doc;
        }

        public static List<PrintLine> ReturnNote(SupplierReturnDto note, ShopDto shop)
        {
            var doc = new List<PrintLine> { LogoLine() };
            doc.AddRange(ShopLines(shop));
            doc.Add(new PrintLine("SUPPLIER RETURN " + note.SrNo, bold: true, center: true));
            doc.Add(new PrintLine("To: " + note.Supplier));
            doc.Add(new PrintLine("Date", Fmt.Time(note.IssuedAt)));
            doc.Add(new PrintLine("Issued by", note.IssuedBy));
            doc.Add(new PrintLine("Reason: " + note.Reason.Replace('_', ' ')));
            if (!string.IsNullOrEmpty(note.Note)) doc.Add(new PrintLine(note.Note));
            doc.Add(new PrintLine { Rule = true });
            foreach (var l in note.Lines)
            {
                doc.Add(new PrintLine(l.Name));
                doc.Add(new PrintLine($"  Batch {l.BatchNo}, expiry {l.ExpiryDate}"));
                doc.Add(l.UnitCostCents == null ? new PrintLine($"  Units: {l.Qty}")
                    : new PrintLine($"  {l.Qty - l.FreeQty} x {Money.Format(l.UnitCostCents.Value)}", Money.Format((l.Qty - l.FreeQty) * l.UnitCostCents.Value)));
                if (l.FreeQty > 0 && l.UnitCostCents != null) doc.Add(new PrintLine($"  Free units, no credit: {l.FreeQty}"));
            }
            doc.Add(new PrintLine { Rule = true });
            if (note.TotalCents != null) doc.Add(new PrintLine("CREDIT Rs", Money.Format(note.TotalCents.Value), bold: true));
            doc.Add(new PrintLine("Received by (supplier):"));
            doc.Add(new PrintLine(" "));
            doc.Add(new PrintLine { Rule = true });
            doc.Add(new PrintLine { Barcode = note.SrNo });
            return doc;
        }

        /// <summary>Draws the document and returns the height used.</summary>
        public static float Draw(Graphics g, IEnumerable<PrintLine> doc, int width = Width)
        {
            float y = 0;
            using (var normal = new Font("Arial", 8.5f))
            using (var bold = new Font("Arial", 9.5f, FontStyle.Bold))
            using (var big = new Font("Arial", 13f, FontStyle.Bold))
            {
                foreach (var line in doc)
                {
                    if (line.Barcode != null) { y += DrawBarcode(g, line.Barcode, y, width); continue; }
                    if (line.Image != null)
                    {
                        float wide = Math.Min(ImageWidth, width), high = wide * line.Image.Height / line.Image.Width;
                        g.DrawImage(line.Image, (width - wide) / 2, y, wide, high);
                        y += high + 6;
                        continue;
                    }
                    if (line.Rule)
                    {
                        using (var dash = new Pen(Color.Silver) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash }) g.DrawLine(dash, 0, y + 4, width, y + 4);
                        y += 9;
                        continue;
                    }
                    var font = line.Big ? big : line.Bold ? bold : normal;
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

        private static float DrawBarcode(Graphics g, string text, float y, int width)
        {
            const float height = 45;
            var runs = Code39.Encode(text).ToList();
            float units = runs.Sum(r => r.Width), narrow = Math.Min(1.5f, width / units);   // the preview can be narrower
            float x = Math.Max(0, (width - units * narrow) / 2);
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

        /// <summary>
        /// Sends the job; false when it was cancelled, as when the Save box of a PDF printer is closed. No "Printing" box is
        /// shown: a cancel there leaves EndPrint saying nothing was cancelled, so a part page would count as printed.
        /// </summary>
        internal static bool Send(PrintDocument doc)
        {
            doc.PrintController = new StandardPrintController();
            bool sent = true;
            doc.PrintPage += (s, e) => sent &= !e.Cancel;       // added last, so it sees what the drawing decided
            doc.EndPrint += (s, e) => sent &= !e.Cancel;
            doc.Print();
            return sent;
        }

        private static bool ToPrinter(string title, List<PrintLine> doc)
        {
            try
            {
                using (var pd = new PrintDocument { DocumentName = title })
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
                    return Send(pd);
                }
            }
            catch (Exception ex)     // whatever went wrong, the user is told
            {
                Failed = true;
                Ui.Error($"Could not print {title}: {ex.Message}\nThe record is saved; only the printout failed.");
                return false;
            }
        }
    }
}
