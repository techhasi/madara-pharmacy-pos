using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Madara.Shared;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Madara.Client
{
    /// <summary>A label stock. Lengths are hundredths of an inch; a height of 0 is the continuous receipt roll.</summary>
    public class LabelSize
    {
        public string Key, Name;
        public int Width, Height;

        public static readonly LabelSize[] All =
        {
            new LabelSize { Key = "50x25", Name = "50 x 25 mm", Width = 197, Height = 98 },
            new LabelSize { Key = "50x30", Name = "50 x 30 mm", Width = 197, Height = 118 },
            new LabelSize { Key = "60x40", Name = "60 x 40 mm", Width = 236, Height = 157 },
            new LabelSize { Key = "70x40", Name = "70 x 40 mm", Width = 276, Height = 157 },
            new LabelSize { Key = "roll80", Name = "80 mm receipt roll", Width = Printing.Width, Height = 0 }
        };

        public const int MinWidthMm = 30, MaxWidthMm = 110, MinHeightMm = 20, MaxHeightMm = 150;
        public const string CustomKey = "custom";

        /// <summary>A stock of the owner's own size.</summary>
        public static LabelSize Custom(int widthMm, int heightMm) => new LabelSize
        {
            Key = CustomKey, Name = $"Custom {widthMm} x {heightMm} mm", Width = Hundredths(widthMm), Height = Hundredths(heightMm)
        };
        private static int Hundredths(int mm) => (int)Math.Round(mm * 100 / 25.4);

        public static LabelSize Default => All[1];
        public static LabelSize Find(string key) => All.FirstOrDefault(s => s.Key == key) ?? Default;
        public override string ToString() => Name;
    }

    /// <summary>What goes on one label. It is printed and forgotten: nothing here is saved, least of all the patient.</summary>
    public class LabelData
    {
        public string ShopName = "", Phone = "", Medicine = "", Patient = "", Amount = "", Unit = "",
                      Frequency = "", Side = "", Meals = "", Days = "", Instructions = "", Date = "", BillNo = "";

        /// <summary>"5 ml  3 times daily".</summary>
        public string DoseLine
        {
            get
            {
                string amount = Amount.Trim(), unit = Unit.Trim(), dose;
                if (unit == "apply") dose = ("Apply " + amount).Trim();
                else if (amount == "") dose = "";
                else if (amount == "1" && (unit == "drops" || unit == "tablets")) dose = "1 " + unit.TrimEnd('s');
                else dose = (amount + " " + unit).Trim();
                return string.Join("  ", new[] { dose, Frequency.Trim() }.Where(s => s != ""));
            }
        }

        /// <summary>"Left eye, after meals, for 5 days".</summary>
        public string DetailLine
        {
            get
            {
                string days = Days.Trim();
                if (days != "") days = "for " + days + (days == "1" ? " day" : " days");
                return string.Join(", ", new[] { Side.Trim(), Meals.Trim(), days }.Where(s => s != ""));
            }
        }
    }

    /// <summary>The owner's phrase lists, and the shop's name and phone as printed on receipts.</summary>
    public class LabelSettings
    {
        public string ShopName = "", Phone = "";
        public string[] Frequencies = new string[0], Sides = new string[0], Meals = new string[0],
                        Instructions = new string[0], Syrup = new string[0], Drops = new string[0];
        internal Api Api;                   // for the print log

        public static async Task<LabelSettings> Load(Api api)
        {
            var shop = await api.Get<ShopDto>("shop");
            var all = (await api.Get<JObject>("labels/settings"))["settings"];
            string Value(string key) => (string)all[key] ?? "";
            string[] Lines(string key) => Value(key).Split('\r', '\n').Select(l => l.Trim()).Where(l => l != "").ToArray();
            return new LabelSettings
            {
                Api = api, ShopName = shop.Name ?? "", Phone = shop.Phone ?? "",
                Frequencies = Lines("label_frequencies"), Sides = Lines("label_sides"), Meals = Lines("label_meals"),
                Instructions = Lines("label_instructions"), Syrup = Lines("label_syrup_instructions"), Drops = Lines("label_drops_instructions")
            };
        }
    }

    /// <summary>This counter's label printer and label size. Kept on the PC, like the receipt printer.</summary>
    public class LabelChoice
    {
        /// <summary>Replaced in tests.</summary>
        internal static string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MadaraPOS", "label-printer.json");

        public string Printer = "";          // "" is the Windows default
        public string Size = LabelSize.Default.Key;
        public int WidthMm = 50, HeightMm = 30;     // used when Size is custom

        /// <summary>The stock in this PC's printer. A custom size out of range counts as not set.</summary>
        [JsonIgnore]
        public LabelSize Stock
            => Size == LabelSize.CustomKey && WidthMm >= LabelSize.MinWidthMm && WidthMm <= LabelSize.MaxWidthMm
               && HeightMm >= LabelSize.MinHeightMm && HeightMm <= LabelSize.MaxHeightMm
                ? LabelSize.Custom(WidthMm, HeightMm) : LabelSize.Find(Size);

        public static LabelChoice Load()
        {
            try { return JsonConvert.DeserializeObject<LabelChoice>(File.ReadAllText(FilePath)) ?? new LabelChoice(); }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException) { return new LabelChoice(); }
        }

        /// <summary>False when the choice could not be written; the user has been told.</summary>
        public bool Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(this));
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Ui.Error("Could not save the label printer choice: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>Where the layout ended. Fits is false when the words are too long for the label even in the smallest type.</summary>
    public struct LabelFit
    {
        public bool Fits;
        public float Scale, Bottom, Height;     // Bottom is the lowest ink, Height the label's height used
    }

    /// <summary>Lays out and prints dosage labels. All lengths are hundredths of an inch, on screen and on paper.</summary>
    public static class Labels
    {
        private const float Margin = 5, Floor = 4.5f;       // floor: the smallest type in points that still reads

        /// <summary>Replaced in tests.</summary>
        public static Func<LabelData, LabelSize, int, bool> Print = ToPrinter;

        /// <summary>Set when the printer refused the last label.</summary>
        internal static bool Failed;

        /// <summary>False, with the reason already shown, when the label did not go to the printer.</summary>
        internal static bool TryPrint(LabelData data, LabelSize size, int copies)
        {
            Failed = false;
            bool sent = Print(data, size, copies);   // false when cancelled, as when the PDF Save box is closed
            return sent && !Failed;
        }

        /// <summary>Sinhala needs a Sinhala font: Iskoola Pota (Windows 8.1), else Nirmala UI. Everything else is Segoe UI.</summary>
        internal static string FontFor(string text)
        {
            if (!text.Any(c => c >= '\u0D80' && c <= '\u0DFF')) return "Segoe UI";
            using (var installed = new InstalledFontCollection())
            {
                var names = installed.Families.Select(f => f.Name).ToList();
                return new[] { "Iskoola Pota", "Nirmala UI" }.FirstOrDefault(names.Contains) ?? "Segoe UI";
            }
        }

        private class Block
        {
            public string Text, Right;
            public float Points;
            public bool Bold, Center;
        }

        private static List<Block> Body(LabelData d)
        {
            var blocks = new List<Block>();
            void Add(string text, float points, bool bold = false, bool center = false, string right = null)
            {
                if (!string.IsNullOrWhiteSpace(text) || !string.IsNullOrEmpty(right))
                    blocks.Add(new Block { Text = text.Trim(), Right = right, Points = points, Bold = bold, Center = center });
            }
            Add(d.Medicine, 8.5f, bold: true, center: true);
            Add(d.DoseLine, 11f, bold: true, center: true);
            Add(d.DetailLine, 7f, center: true);
            foreach (var line in d.Instructions.Split('\r', '\n')) Add(line, 6.5f, center: true);
            if (d.Patient.Trim() != "") Add("Patient: " + d.Patient.Trim(), 7f);
            Add(d.Date, 6f, right: d.BillNo == "" ? null : "Invoice " + d.BillNo);
            return blocks;
        }

        /// <summary>Draws the label in the largest type that fits its stock.</summary>
        public static LabelFit Draw(Graphics g, LabelData data, LabelSize size)
        {
            var was = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;      // measures the same at any printer resolution
            var fit = new LabelFit();
            if (size.Height == 0)
            {
                fit.Scale = 1.3f;
                fit.Bottom = Lay(g, data, size.Width, fit.Scale, false);
                fit.Height = (float)Math.Ceiling(fit.Bottom + Margin);
                fit.Fits = true;
            }
            else
            {
                fit.Height = size.Height;
                for (int step = 32; step >= 10; step--)
                {
                    fit.Scale = step / 20f;
                    fit.Bottom = Lay(g, data, size.Width, fit.Scale, false);
                    fit.Fits = fit.Bottom <= size.Height - Margin;
                    if (fit.Fits) break;
                }
            }
            Lay(g, data, size.Width, fit.Scale, true);
            using (var edge = new Pen(Color.Black, 0.8f)) g.DrawRectangle(edge, 2, 2, size.Width - 4, fit.Height - 4);
            g.TextRenderingHint = was;
            return fit;
        }

        private static Font Type(string text, float points, float scale, bool bold)
            => new Font(FontFor(text), Math.Max(Floor, points * scale) * 100 / 72, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.World);

        /// <summary>Measures, and draws when asked. Returns the bottom of the last line.</summary>
        private static float Lay(Graphics g, LabelData d, int width, float scale, bool draw)
        {
            float inner = width - 2 * Margin, y = Margin;
            using (var near = new StringFormat())
            using (var centre = new StringFormat { Alignment = StringAlignment.Center })
            using (var far = new StringFormat { Alignment = StringAlignment.Far })
            {
                float Write(string text, Font font, float x, float top, float room, StringFormat format)
                {
                    var size = g.MeasureString(text, font, (int)room, format);
                    if (draw) g.DrawString(text, font, Brushes.Black, new RectangleF(x, top, (int)room, size.Height + 1), format);
                    return size.Height;
                }

                // logo, shop name and phone
                using (var name = Type(d.ShopName, 7f, scale, true))
                using (var phone = Type(d.Phone, 6.5f, scale, false))
                {
                    float line = g.MeasureString("X", name).Height;
                    float logoHeight = line * 1.2f, logoWidth = logoHeight * Brand.Mark.Width / Brand.Mark.Height;
                    float left = Margin + logoWidth + 3, room = width - Margin - left;
                    bool oneLine = d.Phone == "" || g.MeasureString(d.ShopName, name).Width + g.MeasureString(d.Phone, phone).Width <= room;
                    float words = Write(d.ShopName, name, left, y, room, near);
                    if (d.Phone != "")
                    {
                        if (oneLine) Write(d.Phone, phone, left, y, room, far);
                        else words += Write(d.Phone, phone, left, y + words, room, near);
                    }
                    if (draw) g.DrawImage(Brand.Mark, Margin, y, logoWidth, logoHeight);
                    y += Math.Max(words, logoHeight) + 1;
                }
                if (draw) using (var rule = new Pen(Color.Black, 0.6f)) g.DrawLine(rule, Margin, y, width - Margin, y);
                y += 1;

                foreach (var block in Body(d))
                    using (var font = Type(block.Text + block.Right, block.Points, scale, block.Bold))
                    {
                        if (block.Right == null)
                        {
                            y += Write(block.Text, font, Margin, y, inner, block.Center ? centre : near);
                            continue;
                        }
                        bool beside = g.MeasureString(block.Text, font).Width + g.MeasureString(block.Right, font).Width <= inner;
                        float height = block.Text == "" ? 0 : Write(block.Text, font, Margin, y, inner, near);
                        if (beside) height = Math.Max(height, Write(block.Right, font, Margin, y, inner, far));
                        else height += Write(block.Right, font, Margin, y + height, inner, far);
                        y += height;
                    }
            }
            return y;
        }

        /// <summary>The label as a picture, for the preview and tests. 203 dpi is the usual label printer.</summary>
        public static Bitmap Render(LabelData data, LabelSize size, int dpi, out LabelFit fit)
        {
            using (var probe = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(probe))
            {
                g.ScaleTransform(dpi / 100f, dpi / 100f);
                fit = Draw(g, data, size);
            }
            // a label that does not fit is drawn taller, so the preview shows what would be lost
            float height = Math.Max(fit.Height, fit.Bottom + Margin);
            var picture = new Bitmap((int)Math.Ceiling(size.Width * dpi / 100f), (int)Math.Ceiling(height * dpi / 100f));
            picture.SetResolution(dpi, dpi);
            using (var g = Graphics.FromImage(picture))
            {
                g.PageUnit = GraphicsUnit.Pixel;
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.ScaleTransform(dpi / 100f, dpi / 100f);
                Draw(g, data, size);
            }
            return picture;
        }

        /// <summary>A sample for "Print test label".</summary>
        public static LabelData TestLabel(string shop, string phone) => new LabelData
        {
            ShopName = shop, Phone = phone, Medicine = "TEST LABEL - Sample Syrup 100 ml", Amount = "5", Unit = "ml",
            Frequency = "3 times daily", Meals = "after meals", Days = "5", Instructions = "Shake well before use",
            Date = DateTime.Today.ToString("yyyy-MM-dd")
        };

        /// <summary>The print job for this counter's label printer, ready to send.</summary>
        internal static PrintDocument Document(LabelData data, LabelSize size, int copies)
        {
            var pd = new PrintDocument { DocumentName = "Label " + data.Medicine };
            string chosen = LabelChoice.Load().Printer;
            if (chosen != "" && new PrinterSettings { PrinterName = chosen }.IsValid) pd.PrinterSettings.PrinterName = chosen;

            int height = size.Height;
            if (height == 0)        // the roll is cut to the length of the label
            {
                using (var probe = new Bitmap(1, 1))
                using (var g = Graphics.FromImage(probe)) height = (int)Draw(g, data, size).Height;
            }
            int paperWidth = size.Height == 0 ? 315 : size.Width;       // 80 mm paper, 280 printable
            pd.DefaultPageSettings.PaperSize = new PaperSize("Label " + size.Key, paperWidth, height);
            pd.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);

            int left = copies;
            pd.PrintPage += (s, e) =>
            {
                // shrink rather than cut off where the printer cannot reach the edges of the stock
                var area = e.PageSettings.PrintableArea;
                float shrink = Math.Min(1f, Math.Min(area.Width / size.Width, area.Height / height));
                if (shrink > 0) e.Graphics.ScaleTransform(shrink, shrink);
                Draw(e.Graphics, data, size);
                e.HasMorePages = --left > 0;
            };
            return pd;
        }

        /// <summary>False when nothing went to the printer: the Save box of a PDF printer was closed, or printing failed.</summary>
        private static bool ToPrinter(LabelData data, LabelSize size, int copies)
        {
            try
            {
                using (var pd = Document(data, size, copies))
                {
                    return Printing.Send(pd);
                }
            }
            catch (Exception ex)     // whatever went wrong, it must not pass for a printed label
            {
                Failed = true;
                Ui.Error("Could not print the label: " + ex.Message);
                return false;
            }
        }
    }
}
