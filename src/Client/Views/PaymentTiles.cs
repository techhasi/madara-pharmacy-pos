using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Madara.Client.Views
{
    /// <summary>A large touch tile: a picture above the name, with the key badge in the corner.</summary>
    internal abstract class PictureTile : FlatButton
    {
        private static readonly Font BadgeFont = Theme.Px("Segoe UI", 8f);
        private bool _over;

        protected PictureTile(string text, Action click)
        {
            Text = text;
            Kind = ButtonKind.Tile;
            Dock = DockStyle.Fill;
            MinimumSize = Size.Empty;
            Margin = new Padding(3);
            Padding = new Padding(0);
            Click += (s, e) => click();
        }

        /// <summary>Draws the picture inside <paramref name="area"/>.</summary>
        protected abstract void Picture(Graphics g, Rectangle area, Color ink);

        protected override void OnMouseEnter(EventArgs e) { _over = true; base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _over = false; base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var area = new Rectangle(1, 1, Width - 3, Height - 3);
            var ink = Current ? Theme.AccentDark : Theme.Ink;
            using (var path = Theme.Round(area, Math.Max(1, Math.Min(10, area.Height / 2))))
            {
                using (var brush = new SolidBrush(Current || _over ? Theme.AccentSoft : Theme.Card)) g.FillPath(brush, path);
                // the chosen tile, and the one the keyboard is on, have a heavier edge
                using (var pen = new Pen(Current || Focused ? Theme.Accent : Theme.Line, Current || Focused ? 2.5f : 1f)) g.DrawPath(pen, path);
            }

            var font = Height >= 60 && Width >= 88 ? Theme.Strong : Theme.Small;
            int words = font.Height + 2, room = Height - words - 10;
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            if (room >= 14)
            {
                int high = Math.Min(room, 56), top = (Height - high - words) / 2;
                Picture(g, new Rectangle(4, top, Width - 8, high), ink);
                TextRenderer.DrawText(g, Text, font, new Rectangle(1, top + high + 2, Width - 2, words), ink, flags);
            }
            else TextRenderer.DrawText(g, Text, font, new Rectangle(3, 0, Width - 6, Height), ink, flags);

            if (string.IsNullOrEmpty(Key)) return;
            var badge = new Rectangle(Width - TextRenderer.MeasureText(Key, BadgeFont).Width - 7, 4, TextRenderer.MeasureText(Key, BadgeFont).Width + 2, 16);
            using (var path = Theme.Round(badge, 4))
            using (var brush = new SolidBrush(Current || _over ? Theme.Card : Theme.Page)) g.FillPath(brush, path);
            TextRenderer.DrawText(g, Key, BadgeFont, badge, Theme.Muted, flags);
        }
    }

    /// <summary>One way of paying: cash (no tag) or the method in <see cref="Control.Tag"/>.</summary>
    internal sealed class MethodTile : PictureTile
    {
        public MethodTile(string text, string method, Action click) : base(text, click) { Tag = method; }

        protected override void Picture(Graphics g, Rectangle area, Color ink)
        {
            // drawn on a 32 x 32 grid and scaled to the room there is
            float scale = Math.Min(area.Width, area.Height) / 32f;
            var state = g.Save();
            g.TranslateTransform(area.X + (area.Width - 32 * scale) / 2, area.Y + (area.Height - 32 * scale) / 2);
            g.ScaleTransform(scale, scale);
            using (var p = new Pen(ink, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                void L(float x1, float y1, float x2, float y2) => g.DrawLine(p, x1, y1, x2, y2);
                void Box(float l, float t, float w, float h) => g.DrawRectangle(p, l, t, w, h);
                void Ring(float l, float t, float w, float h) => g.DrawEllipse(p, l, t, w, h);
                switch (Tag as string)
                {
                    case null: Box(2, 8, 28, 16); Ring(12, 12, 8, 8); L(6, 16, 8, 16); L(24, 16, 26, 16); break;
                    case "card": Box(2, 7, 28, 18); L(2, 13, 30, 13); L(7, 20, 14, 20); break;
                    case "credit": Ring(3, 3, 26, 26); L(16, 9, 16, 16); L(16, 16, 22, 19); break;          // a clock: paid later
                    case "cheque": Box(2, 7, 28, 18); L(6, 13, 18, 13); L(6, 17, 14, 17); g.DrawBezier(p, 16, 21, 19, 16, 22, 24, 26, 19); break;
                    case "lankaQR":
                        Box(4, 4, 9, 9); Box(19, 4, 9, 9); Box(4, 19, 9, 9);
                        L(19, 19, 22, 19); L(27, 19, 28, 19); L(23, 23, 25, 23); L(19, 28, 20, 28); L(28, 26, 28, 28); break;
                    case "transfer": L(4, 11, 26, 11); L(20, 5, 26, 11); L(20, 17, 26, 11); L(28, 23, 6, 23); L(12, 17, 6, 23); L(12, 29, 6, 23); break;
                    case "wallet": Box(3, 9, 26, 19); L(3, 9, 22, 3); L(22, 3, 22, 9); Box(19, 15, 10, 7); break;
                    case "voucher":
                        g.DrawPolygon(p, new[] { new PointF(2, 7), new PointF(30, 7), new PointF(30, 13), new PointF(27, 16), new PointF(30, 19),
                                                 new PointF(30, 25), new PointF(2, 25), new PointF(2, 19), new PointF(5, 16), new PointF(2, 13) });
                        Ring(10, 11, 3, 3); Ring(18, 18, 3, 3); L(20, 11, 11, 21); break;
                }
            }
            g.Restore(state);
        }
    }

    /// <summary>One of the shop's card companies, shown as a plain coloured card. No brand logo is copied.</summary>
    internal sealed class CardTile : PictureTile
    {
        public CardTile(string company, Action click) : base(company, click) { }

        /// <summary>The colour and short mark for a company name; a name not known here gets grey and its first letters.</summary>
        internal static (Color Colour, string Mark) Look(string company)
        {
            string n = new string(company.ToLowerInvariant().Where(char.IsLetter).ToArray());
            if (n.Contains("visa")) return (Color.FromArgb(26, 31, 113), "VISA");
            if (n.Contains("master")) return (Color.FromArgb(235, 90, 0), "MC");
            if (n.Contains("amex") || n.Contains("american")) return (Color.FromArgb(0, 111, 207), "AMEX");
            if (n.Contains("union")) return (Color.FromArgb(196, 30, 58), "UP");
            if (n.Contains("jcb")) return (Color.FromArgb(14, 76, 150), "JCB");
            if (n.Contains("diners")) return (Color.FromArgb(0, 74, 128), "DC");
            if (n.Contains("discover")) return (Color.FromArgb(214, 108, 0), "DISC");
            if (n.StartsWith("other")) return (Color.FromArgb(100, 112, 128), "\u2022\u2022\u2022");
            return (Color.FromArgb(70, 84, 102), company.Substring(0, Math.Min(3, company.Length)).ToUpperInvariant());
        }

        protected override void Picture(Graphics g, Rectangle area, Color ink)
        {
            var (colour, mark) = Look(Text);
            // narrow enough to leave the corner to the key badge
            int high = area.Height, wide = Math.Min(Math.Max(40, area.Width - 72), high * 8 / 5);
            var card = new Rectangle(area.X + (area.Width - wide) / 2, area.Y, wide, high);
            using (var path = Theme.Round(card, Math.Max(2, Math.Min(6, high / 4))))
            using (var brush = new SolidBrush(colour)) g.FillPath(brush, path);
            if (high >= 30)
                using (var chip = new SolidBrush(Color.FromArgb(232, 196, 92))) g.FillRectangle(chip, card.X + 5, card.Y + 5, wide / 5, high / 5);
            using (var font = new Font("Segoe UI", Math.Max(8f, high * 0.3f), FontStyle.Bold, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, mark, font, new Rectangle(card.X, card.Y + high / 4, wide, high * 3 / 4), Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}
