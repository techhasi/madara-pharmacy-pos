using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using ClosedXML.Excel;
using Madara.Shared;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Shapes;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using BorderStyle = MigraDoc.DocumentObjectModel.BorderStyle;
using Orientation = MigraDoc.DocumentObjectModel.Orientation;

namespace Madara.Client
{
    /// <summary>Money in a report cell, kept as integer cents until it is written.</summary>
    internal readonly struct Cents
    {
        public readonly long Value;
        public Cents(long value) { Value = value; }
        public override string ToString() => Money.Format(Value);
    }

    /// <summary>What one export holds. Cells are string, int, long, decimal, <see cref="Cents"/> or null.</summary>
    internal class ReportDocument
    {
        public string Title, Sheet, Period, Filters;
        public ShopDto Shop;
        public string[] Columns;
        public bool[] Right;
        public List<object[]> Rows = new List<object[]>();
        public object[] Totals;
        /// <summary>Headline figures above the table in Excel and PDF; the values are cells like any other.</summary>
        public List<(string Label, object Value)> Summary = new List<(string, object)>();
        /// <summary>Leading columns repeated when a PDF has to split the rest over several tables.</summary>
        public int KeyColumns = 1;
        public byte[] Chart;
        public string ChartCaption;
    }

    /// <summary>Writes a report as Excel, PDF or CSV, by the extension of the file chosen.</summary>
    internal static class ReportExport
    {
        public static string Text(object value)
            => value is decimal d ? d.ToString("0.##", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

        public static string Dates(string from, string to) => $"FROM {Day(from)} TO {Day(to)}";
        public static string Day(string iso)
            => DateTime.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("dd-MMM-yy", CultureInfo.InvariantCulture);

        /// <summary>A button that offers the three formats. <paramref name="chart"/> adds the "Include chart" tick.</summary>
        public static Button Button(string text, Action<string> export, Action<bool> chart)
        {
            var menu = new ContextMenuStrip { Font = Theme.Body, ShowImageMargin = false, ShowCheckMargin = chart != null };
            menu.Items.Add("Excel (.xlsx)", null, (s, e) => export("xlsx"));
            menu.Items.Add("PDF", null, (s, e) => export("pdf"));
            menu.Items.Add("CSV", null, (s, e) => export("csv"));
            if (chart != null)
            {
                var tick = new ToolStripMenuItem("Include chart in PDF") { CheckOnClick = true };
                tick.CheckedChanged += (s, e) => chart(tick.Checked);
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(tick);
            }
            Button button = null;
            button = Make.Button(text, () => menu.Show(button, 0, button.Height));
            button.ContextMenuStrip = menu;
            button.Disposed += (s, e) => menu.Dispose();
            return button;
        }

        /// <summary>False, with the reason shown, when the file cannot be written (often because it is open in Excel).</summary>
        public static bool Save(ReportDocument doc, string path)
        {
            try
            {
                string type = Path.GetExtension(path).ToLowerInvariant();
                if (type == ".xlsx") Excel(doc, path);
                else if (type == ".pdf") Pdf(doc, path);
                else Csv(doc, path);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Ui.Error("Could not save the file: " + ex.Message);
                return false;
            }
        }

        // ── CSV: the table only ──────────────────────────────────────────────
        private static void Csv(ReportDocument doc, string path)
        {
            var csv = new StringBuilder();
            void Line(IEnumerable<string> cells) => csv.Append(string.Join(",", cells)).Append("\r\n");
            Line(doc.Columns.Select(Quote));
            foreach (var row in doc.Rows)
                // a number may start with a minus sign and is still a number, so only text is guarded
                Line(row.Select(v => v is Cents c ? c.ToString().Replace(",", "") : v is string s ? Quote(s) : Text(v)));
            File.WriteAllText(path, csv.ToString(), new UTF8Encoding(true));
        }

        /// <summary>A name starting like this would run as a formula in a spreadsheet.</summary>
        private static bool LooksLikeFormula(string value) => value.Length > 0 && "=+-@\t\r".IndexOf(value[0]) >= 0;

        private static string Quote(string value)
        {
            if (LooksLikeFormula(value)) value = "'" + value;
            return value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        // ── Excel ────────────────────────────────────────────────────────────
        private static void Excel(ReportDocument doc, string path)
        {
            using (var book = new XLWorkbook())
            {
                var sheet = book.AddWorksheet(doc.Sheet);
                int row = 1;
                void Title(string value, bool bold = false, double size = 11)
                {
                    if (string.IsNullOrEmpty(value)) return;
                    var cell = sheet.Cell(row++, 1);
                    Put(cell, value);
                    cell.Style.Font.Bold = bold;
                    cell.Style.Font.FontSize = size;
                }
                Title((doc.Shop.Name ?? "").ToUpperInvariant(), true, 14);
                Title(doc.Shop.Address);
                Title(string.Join("   ", Contacts(doc.Shop)));
                Title(doc.Title, true, 12);
                Title(doc.Period);
                Title(doc.Filters);
                Title(PrintedOn());

                int first = row + 1;
                if (doc.Summary.Count > 0)
                {
                    row++;
                    foreach (var (label, value) in doc.Summary)
                    {
                        Put(sheet.Cell(row, 1), label);
                        Put(sheet.Cell(row++, 2), value);
                    }
                }

                int head = row + 1;
                if (doc.Summary.Count == 0) first = head;
                for (int c = 0; c < doc.Columns.Length; c++)
                {
                    var cell = sheet.Cell(head, c + 1);
                    Put(cell, doc.Columns[c]);
                    cell.Style.Font.Bold = true;
                    cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
                    if (doc.Right[c]) cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                }
                row = head + 1;
                void Write(object[] values)
                {
                    for (int c = 0; c < values.Length; c++) Put(sheet.Cell(row, c + 1), values[c]);
                    row++;
                }
                foreach (var values in doc.Rows) Write(values);
                if (doc.Totals != null)
                {
                    var total = sheet.Range(row, 1, row, doc.Columns.Length);
                    Write(doc.Totals);
                    total.Style.Font.Bold = true;
                    total.Style.Border.TopBorder = XLBorderStyleValues.Thin;
                }
                sheet.SheetView.FreezeRows(head);
                // from the header down, so the long title lines do not widen the first column
                sheet.Columns(1, Math.Max(2, doc.Columns.Length)).AdjustToContents(first, row, 6, 60);
                sheet.PageSetup.SetRowsToRepeatAtTop(head, head);
                book.SaveAs(path);
            }
        }

        /// <summary>Numbers go in as numbers. An .xlsx holds them as doubles; nothing is calculated with them here.</summary>
        private static void Put(IXLCell cell, object value)
        {
            switch (value)
            {
                case null: return;
                case Cents money:
                    cell.Value = money.Value / 100m;
                    cell.Style.NumberFormat.Format = "#,##0.00";
                    return;
                case int i: cell.Value = i; break;
                case long l: cell.Value = l; break;
                case decimal d:
                    cell.Value = d;
                    cell.Style.NumberFormat.Format = "#,##0.00";
                    return;
                default:
                    string text = Text(value);
                    cell.Value = text;
                    if (LooksLikeFormula(text)) cell.Style.IncludeQuotePrefix = true;     // stays text even if edited
                    return;
            }
            cell.Style.NumberFormat.Format = "#,##0";
        }

        private static IEnumerable<string> Contacts(ShopDto shop)
        {
            if (!string.IsNullOrEmpty(shop.Phone)) yield return "TP: " + shop.Phone;
            if (!string.IsNullOrEmpty(shop.Email)) yield return shop.Email;
        }

        private static string PrintedOn()
        {
            var now = DateTime.Now;
            return $"Printed On {now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} at: {now.ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant()}";
        }

        // ── PDF, laid out like the shop's stock report ───────────────────────
        private const string Face = "Segoe UI";

        private static bool IsSinhala(string s) => s != null && s.Any(ch => ch >= '\u0D80' && ch <= '\u0DFF');

        private static readonly string Collection = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "Nirmala.ttc");

        // before the first font of the process is made: PdfSharp refuses a resolver after that
        static ReportExport() => GlobalFontSettings.FontResolver = new CollectionFonts();

        /// <summary>Iskoola Pota comes with Windows 8.1; newer Windows may have only Nirmala UI, in a font collection.</summary>
        private static string SinhalaFace()
        {
            using (var installed = new System.Drawing.Text.InstalledFontCollection())
            {
                bool Has(string name) => installed.Families.Any(f => f.Name == name);
                if (Has("Iskoola Pota")) return "Iskoola Pota";
                if (File.Exists(Collection)) return CollectionFonts.Family;
                return Has("Nirmala UI") ? "Nirmala UI" : Face;
            }
        }

        /// <summary>
        /// PdfSharp 1.50 cannot read a .ttc file, so its first face (Nirmala UI regular) is copied out as a plain
        /// font. Every other family is left to Windows.
        /// </summary>
        private sealed class CollectionFonts : IFontResolver
        {
            public const string Family = "Madara Sinhala";

            public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
                => familyName == Family ? new FontResolverInfo(Family, isBold, isItalic)     // bold and italic are drawn from it
                    : PlatformFontResolver.ResolveTypeface(familyName, isBold, isItalic);

            public byte[] GetFont(string faceName) => faceName == Family ? FirstFace(File.ReadAllBytes(Collection)) : null;

            private static byte[] FirstFace(byte[] all)
            {
                int Number(int at, int size) { int n = 0; for (int i = 0; i < size; i++) n = n << 8 | all[at + i]; return n; }
                int face = Number(12, 4), tables = Number(face + 4, 2), head = 12 + 16 * tables;
                var font = new MemoryStream();
                font.Write(all, face, head);
                for (int t = 0; t < tables; t++)
                {
                    int record = 12 + 16 * t, from = Number(face + record + 8, 4), length = Number(face + record + 12, 4);
                    int to = (int)font.Length;
                    font.Position = record + 8;
                    font.Write(new[] { (byte)(to >> 24), (byte)(to >> 16), (byte)(to >> 8), (byte)to }, 0, 4);
                    font.Position = to;
                    font.Write(all, from, length);
                    while (font.Length % 4 != 0) font.WriteByte(0);
                    font.Position = font.Length;
                }
                return font.ToArray();
            }
        }

        /// <summary>
        /// PdfSharp draws letters in the order typed and does no shaping. The vowel signs written to the left of their
        /// consonant are moved there, and the two-part ones split round it.
        /// </summary>
        private static string Visual(string s)
        {
            if (!IsSinhala(s)) return s;
            s = s.Replace("\u0DDA", "\u0DD9\u0DCA").Replace("\u0DDC", "\u0DD9\u0DCF")
                 .Replace("\u0DDD", "\u0DD9\u0DCF\u0DCA").Replace("\u0DDE", "\u0DD9\u0DDF");
            // a consonant, with any joined to it (virama, zero width joiner, consonant)
            return Regex.Replace(s, "((?:[\u0D9A-\u0DC6]\u0DCA\u200D)*[\u0D9A-\u0DC6])([\u0DD9\u0DDB])", "$2$1");
        }
        private const double Size = 8, Margin = 12, Padding = 7;      // points, millimetres, points

        private static void Pdf(ReportDocument report, string path)
        {
            var all = report.Totals == null ? report.Rows : report.Rows.Concat(new[] { report.Totals }).ToList();
            // Segoe UI has no Sinhala letters, so a report that holds any is set in a face that does
            string face = all.SelectMany(r => r).OfType<string>()
                .Concat(new[] { report.Shop.Name, report.Shop.Address, report.Filters }).Any(IsSinhala) ? SinhalaFace() : Face;
            double[] need = new double[report.Columns.Length], least = new double[report.Columns.Length], full = new double[report.Columns.Length];
            using (var g = XGraphics.CreateMeasureContext(new XSize(2000, 2000), XGraphicsUnit.Point, XPageDirection.Downwards))
            {
                XFont plain = new XFont(face, Size), bold = new XFont(face, Size, XFontStyle.Bold);
                double Width(string text, XFont font) => g.MeasureString(text, font).Width + Padding;
                for (int c = 0; c < report.Columns.Length; c++)
                {
                    // a heading may wrap between words; a figure may not
                    double word = report.Columns[c].Split(' ').Max(w => Width(w, bold));
                    double widest = all.Select(r => r[c] == null ? 0 : Width(Text(r[c]), bold)).DefaultIfEmpty(0).Max();
                    need[c] = Math.Max(word, report.Right[c] ? widest : Math.Min(220, widest));
                    least[c] = report.Right[c] ? need[c] : Math.Max(word, Math.Min(need[c], 90));
                    full[c] = Math.Max(need[c], Width(report.Columns[c], bold));       // the heading on one line
                }
            }
            double number = 12 + 5 * report.Rows.Count.ToString(CultureInfo.InvariantCulture).Length;
            double portrait = Unit.FromMillimeter(210 - 2 * Margin).Point, landscape = Unit.FromMillimeter(297 - 2 * Margin).Point;
            bool wide = report.Columns.Length > 7 || number + least.Sum() > portrait;
            double room = (wide ? landscape : portrait) - number;

            var doc = new Document();
            doc.Info.Title = report.Title;
            doc.Info.Author = report.Shop.Name ?? "";
            var normal = doc.Styles[StyleNames.Normal];
            normal.Font.Name = face;
            normal.Font.Size = Size;

            var section = doc.AddSection();
            section.PageSetup = doc.DefaultPageSetup.Clone();
            section.PageSetup.PageFormat = PageFormat.A4;
            section.PageSetup.Orientation = wide ? Orientation.Landscape : Orientation.Portrait;
            section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromMillimeter(Margin);
            section.PageSetup.HeaderDistance = Unit.FromMillimeter(8);
            section.PageSetup.TopMargin = Unit.FromMillimeter(44);
            section.PageSetup.BottomMargin = Unit.FromMillimeter(16);
            section.PageSetup.FooterDistance = Unit.FromMillimeter(7);
            Header(section, report, wide ? landscape : portrait);

            var page = section.Footers.Primary.AddParagraph();
            page.Format.Alignment = ParagraphAlignment.Right;
            page.Format.Font.Italic = true;
            page.AddText("Page ");
            page.AddPageField();
            page.AddText(" of ");
            page.AddNumPagesField();

            if (report.Summary.Count > 0)
            {
                var summary = section.AddParagraph(string.Join("     ", report.Summary.Select(s => $"{s.Label}: {(s.Value == null ? "-" : Text(s.Value))}")));
                summary.Format.SpaceAfter = 6;
            }

            if (report.Chart != null)
            {
                var caption = section.AddParagraph(report.ChartCaption ?? "");
                caption.Format.Font.Bold = true;
                var image = section.AddImage("base64:" + Convert.ToBase64String(report.Chart));
                image.LockAspectRatio = true;
                image.Width = Unit.FromPoint(Math.Min(wide ? landscape : portrait, 520));
                section.AddParagraph();
            }

            foreach (var part in Parts(report, need, room)) Grid(section, report, part, need, least, full, number, room);

            bool unicode = all.SelectMany(r => r).OfType<string>()
                .Concat(new[] { report.Shop.Name, report.Shop.Address, report.Filters, report.ChartCaption })
                .Any(s => s != null && s.Any(ch => ch > 0xFF));
            var renderer = new PdfDocumentRenderer(unicode) { Document = doc };
            renderer.RenderDocument();
            renderer.PdfDocument.Save(path);
        }

        private static void Header(Section section, ReportDocument report, double width)
        {
            var header = section.Headers.Primary;
            Table Pair(double left)
            {
                var table = header.AddTable();
                table.AddColumn(Unit.FromPoint(left));
                table.AddColumn(Unit.FromPoint(width - left));
                table.AddRow();
                table.Rows[0].Cells[1].Format.Alignment = ParagraphAlignment.Right;
                return table;
            }

            var top = Pair(width / 2);
            top.Rows[0].VerticalAlignment = VerticalAlignment.Bottom;
            var name = top.Rows[0].Cells[0].AddParagraph();
            using (var png = new MemoryStream())
            {
                Brand.Screen.Save(png, ImageFormat.Png);
                Image logo = name.AddImage("base64:" + Convert.ToBase64String(png.ToArray()));
                logo.LockAspectRatio = true;
                logo.Height = Unit.FromMillimeter(10);
            }
            var shop = name.AddFormattedText("  " + Visual((report.Shop.Name ?? "").ToUpperInvariant()), TextFormat.Bold);
            shop.Size = 16;
            var title = top.Rows[0].Cells[1].AddParagraph(report.Title);
            title.Format.Font.Size = 13;
            title.Format.Font.Bold = true;

            var rule = header.AddParagraph();
            rule.Format.Font.Size = 3;
            rule.Format.SpaceAfter = 3;
            rule.Format.Borders.Bottom.Style = BorderStyle.Dot;
            rule.Format.Borders.Bottom.Width = 1;

            var under = Pair(width * 0.55);
            foreach (var line in new[] { report.Shop.Address }.Concat(Contacts(report.Shop)).Where(l => !string.IsNullOrEmpty(l)))
                under.Rows[0].Cells[0].AddParagraph(Visual(line));
            under.Rows[0].Cells[1].AddParagraph(report.Period);
            under.Rows[0].Cells[1].AddParagraph(PrintedOn());

            var filters = header.AddParagraph(Visual(report.Filters ?? ""));
            filters.Format.Font.Color = Colors.Gray;
            filters.Format.SpaceBefore = 3;
        }

        /// <summary>The columns of each table: all of them, or the key columns with as many of the rest as fit.</summary>
        private static IEnumerable<List<int>> Parts(ReportDocument report, double[] need, double room)
        {
            var all = Enumerable.Range(0, need.Length).ToList();
            var keys = all.Take(report.KeyColumns).ToList();
            double keyWidth = keys.Sum(c => report.Right[c] ? need[c] : Math.Min(need[c], 150));
            if (keyWidth + all.Skip(keys.Count).Sum(c => need[c]) <= room || need.Length <= 12)
            {
                yield return all;
                yield break;
            }
            var part = new List<int>(keys);
            double used = keyWidth;
            foreach (int c in all.Skip(keys.Count))
            {
                if (used + need[c] > room && part.Count > keys.Count)
                {
                    yield return part;
                    part = new List<int>(keys);
                    used = keyWidth;
                }
                part.Add(c);
                used += need[c];
            }
            yield return part;
        }

        private static void Grid(Section section, ReportDocument report, List<int> columns, double[] need, double[] least, double[] full, double number, double room)
        {
            // figures get what they need; the text columns share the rest and wrap
            var widths = columns.Select(c => need[c]).ToArray();
            var text = Enumerable.Range(0, columns.Count).Where(i => !report.Right[columns[i]]).ToList();
            // headings of figure columns go on one line when there is space for that
            var headings = Enumerable.Range(0, columns.Count).Where(i => report.Right[columns[i]]).ToList();
            if (widths.Sum() + headings.Sum(i => full[columns[i]] - widths[i]) <= room)
                foreach (int i in headings) widths[i] = full[columns[i]];
            double spare = room - widths.Sum();
            if (spare < 0 && text.Count > 0)
            {
                double give = text.Sum(i => widths[i] - least[columns[i]]);
                double share = give <= 0 ? 0 : Math.Min(1, -spare / give);
                foreach (int i in text) widths[i] -= (widths[i] - least[columns[i]]) * share;
            }
            else if (spare > 0)
            {
                var stretch = text.Count > 0 ? text : Enumerable.Range(0, columns.Count).ToList();
                double total = stretch.Sum(i => widths[i]);
                foreach (int i in stretch) widths[i] += spare * widths[i] / total;
            }

            var table = section.AddTable();
            table.Rows.LeftIndent = 0;
            table.TopPadding = table.BottomPadding = 1.5;
            table.AddColumn(Unit.FromPoint(number));
            foreach (var width in widths) table.AddColumn(Unit.FromPoint(width));

            Row Add(string first, Func<int, string> cell)
            {
                var row = table.AddRow();
                row.Cells[0].AddParagraph(first);
                for (int i = 0; i < columns.Count; i++)
                {
                    row.Cells[i + 1].AddParagraph(Visual(cell(columns[i])));
                    if (report.Right[columns[i]]) row.Cells[i + 1].Format.Alignment = ParagraphAlignment.Right;
                }
                return row;
            }

            var head = Add("#", c => report.Columns[c]);
            head.HeadingFormat = true;
            head.Format.Font.Bold = true;
            head.Borders.Top.Style = head.Borders.Bottom.Style = BorderStyle.DashSmallGap;
            head.Borders.Top.Width = head.Borders.Bottom.Width = 0.75;
            for (int r = 0; r < report.Rows.Count; r++)
            {
                var values = report.Rows[r];
                Add((r + 1).ToString(CultureInfo.InvariantCulture), c => Text(values[c]));
            }
            if (report.Totals != null)
            {
                var total = Add("", c => Text(report.Totals[c]));
                total.Format.Font.Bold = true;
                total.Borders.Top.Style = total.Borders.Bottom.Style = BorderStyle.DashSmallGap;
                total.Borders.Top.Width = total.Borders.Bottom.Width = 0.75;
            }
            section.AddParagraph().Format.SpaceAfter = 4;
        }
    }
}
