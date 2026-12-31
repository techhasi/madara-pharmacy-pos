using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.Linq;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>
    /// The insurance claim bill on A4 (US-44, format assumed in OQ-127, patient details as in OQ-96). The 80 mm roll helpers cannot lay out a page,
    /// so this draws its own; the shop's address lines come from <see cref="Printing.ShopLines"/>.
    /// </summary>
    internal static class ClaimPrint
    {
        public const int PageWidth = 827, PageHeight = 1169;       // A4 in hundredths of an inch
        private const int Margin = 60, Wide = PageWidth - 2 * Margin;

        /// <summary>True when the job was sent to a printer. Replaced in tests.</summary>
        public static Func<string, ClaimDto, bool> Print = ToPrinter;

        /// <summary>Draws one page starting at bill line <paramref name="next"/>; true when another page is needed.</summary>
        public static bool DrawPage(Graphics g, ClaimDto claim, ref int next, int page)
        {
            using (var normal = new Font("Arial", 10f))
            using (var bold = new Font("Arial", 10f, FontStyle.Bold))
            using (var title = new Font("Arial", 15f, FontStyle.Bold))
            using (var head = new Font("Arial", 18f, FontStyle.Bold))
            using (var pen = new Pen(Color.Black))
            using (var centre = new StringFormat { Alignment = StringAlignment.Center })
            using (var right = new StringFormat { Alignment = StringAlignment.Far })
            {
                float y = Margin;
                void Centred(string text, Font font)
                {
                    float h = g.MeasureString(text, font, Wide, centre).Height;
                    g.DrawString(text, font, Brushes.Black, new RectangleF(Margin, y, Wide, h), centre);
                    y += h + 2;
                }
                // returns the height, so a long value never runs into the next row
                float Cell(string text, Font font, float x, float width, StringFormat format = null)
                {
                    float h = g.MeasureString(text, font, (int)width, format ?? StringFormat.GenericDefault).Height;
                    g.DrawString(text, font, Brushes.Black, new RectangleF(x, y, width, h), format ?? StringFormat.GenericDefault);
                    return h;
                }
                void Pair(string label, string value)
                {
                    Cell(label, bold, Margin, 180);
                    y += Math.Max(Cell(value, normal, Margin + 190, Wide - 190), 18) + 4;
                }
                void Rule()
                {
                    y += 4;
                    g.DrawLine(pen, Margin, y, Margin + Wide, y);
                    y += 8;
                }

                Centred(claim.Shop?.Name ?? "Madara Pharmacy", head);
                foreach (var line in Printing.ShopLines(claim.Shop)) Centred(line.Left, normal);
                y += 8;
                Centred("INSURANCE CLAIM BILL" + (claim.Copy ? " - COPY" : ""), title);
                Rule();
                Pair("Claim no", claim.ClaimNo);
                Pair("Claim date", Fmt.Time(claim.CreatedAt));
                Pair("Invoice no", claim.BillNo);
                Pair("Invoice date", Fmt.Time(claim.BillDate));
                Pair("Patient name", claim.PatientName);
                // a claim made before the age was asked for has none
                if (claim.PatientAge != null) Pair("Patient age", claim.PatientAge.Value.ToString());
                if (!string.IsNullOrEmpty(claim.Doctor)) Pair("Doctor", claim.Doctor);
                Rule();

                const int nameW = 367, qtyW = 70, priceW = 130, amountW = 140;
                float qtyX = Margin + nameW, priceX = qtyX + qtyW, amountX = priceX + priceW;
                Cell("Item", bold, Margin, nameW);
                Cell("Qty", bold, qtyX, qtyW, right);
                Cell("Unit price", bold, priceX, priceW, right);
                y += Cell("Amount (Rs)", bold, amountX, amountW, right);
                Rule();
                int first = next;
                while (next < claim.Lines.Count)
                {
                    var l = claim.Lines[next];
                    float h = Math.Max(g.MeasureString(l.Name, normal, nameW).Height, 18);
                    // leave room for the totals and signatures under the last line
                    if (next > first && y + h > PageHeight - Margin - 220) break;
                    Cell(l.Name, normal, Margin, nameW);
                    Cell(l.Qty.ToString(), normal, qtyX, qtyW, right);
                    Cell(Money.Format(l.UnitPriceCents), normal, priceX, priceW, right);
                    Cell(Money.Format(l.LineTotalCents), normal, amountX, amountW, right);
                    y += h + 3;
                    next++;
                }
                Rule();
                bool more = next < claim.Lines.Count;
                if (!more)
                {
                    void Total(string label, long cents, Font font)
                    {
                        Cell(label, font, priceX - 150, 150 + priceW, right);
                        y += Cell(Money.Format(cents), font, amountX, amountW, right) + 4;
                    }
                    Total("Gross", claim.GrossCents, normal);
                    Total("Discount", claim.DiscountCents, normal);
                    Total("NET Rs", claim.NetCents, bold);
                    if (claim.ReturnsCents > 0) Total("Returned on this invoice", claim.ReturnsCents, normal);
                    y += 70;
                    g.DrawLine(pen, Margin, y, Margin + 260, y);
                    g.DrawLine(pen, Margin + Wide - 260, y, Margin + Wide, y);
                    y += 4;
                    Cell("Patient / claimant signature", normal, Margin, 280);
                    Cell("Pharmacist signature and stamp", normal, Margin + Wide - 280, 280, right);
                }
                if (more || page > 1)
                    g.DrawString($"Page {page}{(more ? " - continued" : "")}", normal, Brushes.Black, Margin, PageHeight - Margin);
                return more;
            }
        }

        private static bool ToPrinter(string title, ClaimDto claim)
        {
            try
            {
                using (var doc = new PrintDocument { DocumentName = title })
                using (var dialog = new PrintDialog { Document = doc, UseEXDialog = true })
                {
                    // the receipt printer cannot take A4, so the person picks the printer each time
                    if (dialog.ShowDialog() != DialogResult.OK) return false;
                    var a4 = doc.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(p => p.Kind == PaperKind.A4);
                    if (a4 != null) doc.DefaultPageSettings.PaperSize = a4;
                    int next = 0, page = 0;
                    doc.BeginPrint += (s, e) => { next = 0; page = 0; };
                    doc.PrintPage += (s, e) =>
                    {
                        // the graphics origin starts at the printable area, not at the edge of the paper
                        e.Graphics.TranslateTransform(-e.PageSettings.HardMarginX, -e.PageSettings.HardMarginY);
                        e.HasMorePages = DrawPage(e.Graphics, claim, ref next, ++page);
                    };
                    doc.Print();
                    return true;
                }
            }
            catch (Exception ex) when (ex is InvalidPrinterException || ex is System.ComponentModel.Win32Exception)
            {
                Ui.Error($"Could not print {title}: {ex.Message}\nThe claim is saved; only the printout failed.");
                return false;
            }
        }
    }
}
