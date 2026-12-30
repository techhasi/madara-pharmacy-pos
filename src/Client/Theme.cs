using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Madara.Client
{
    /// <summary>Colours, fonts and the few custom-drawn controls. GDI+ only, so it looks the same on Windows 8.1.</summary>
    public static class Theme
    {
        public static readonly Color Page = Color.FromArgb(243, 245, 247);
        public static readonly Color Card = Color.White;
        public static readonly Color Line = Color.FromArgb(226, 230, 235);
        public static readonly Color Ink = Color.FromArgb(23, 32, 42);
        public static readonly Color Muted = Color.FromArgb(105, 117, 132);
        public static readonly Color Accent = Color.FromArgb(13, 122, 111);
        public static readonly Color AccentSoft = Color.FromArgb(225, 243, 240);
        public static readonly Color Danger = Color.FromArgb(196, 53, 53);
        public static readonly Color Good = Color.FromArgb(21, 128, 61);
        public static readonly Color Warning = Color.FromArgb(194, 101, 0);
        public static readonly Color Side = Color.FromArgb(17, 43, 48);
        public static readonly Color SideText = Color.FromArgb(184, 204, 206);

        public static readonly Font Body = new Font("Segoe UI", 10f);
        public static readonly Font Small = new Font("Segoe UI", 9f);
        public static readonly Font Strong = new Font("Segoe UI Semibold", 10f);
        public static readonly Font Heading = new Font("Segoe UI Semibold", 15f);
        public static readonly Font Figure = new Font("Segoe UI Semibold", 24f);

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>Flat table: tall rows, soft header, tinted selection. A row's own ForeColor is kept.</summary>
        public static void Style(ListView list)
        {
            list.BorderStyle = BorderStyle.None;
            list.Font = Body;
            list.ForeColor = Ink;
            list.BackColor = Card;
            list.OwnerDraw = true;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.SmallImageList = new ImageList { ImageSize = new Size(1, 30) };       // sets the row height
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(list, true, null);

            list.DrawColumnHeader += (s, e) =>
            {
                using (var back = new SolidBrush(Page)) e.Graphics.FillRectangle(back, e.Bounds);
                Text(e.Graphics, e.Header.Text.ToUpperInvariant(), Small, e.Bounds, Muted, e.Header.TextAlign);
            };
            list.DrawItem += (s, e) => { };         // every cell is drawn below
            list.DrawSubItem += (s, e) =>
            {
                bool selected = e.Item.Selected;
                using (var back = new SolidBrush(selected ? AccentSoft : Card)) e.Graphics.FillRectangle(back, e.Bounds);
                using (var pen = new Pen(Line)) e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var colour = e.Item.ForeColor == SystemColors.WindowText ? Ink : e.Item.ForeColor;
                Text(e.Graphics, e.SubItem.Text, Body, e.Bounds, colour, e.Header.TextAlign);
            };

            // the widest column takes up whatever width is left
            int[] designed = null;
            list.SizeChanged += (s, e) =>
            {
                if (list.Columns.Count == 0) return;
                designed = designed ?? list.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
                int widest = Array.IndexOf(designed, designed.Max());
                int others = designed.Where((w, i) => i != widest).Sum();
                list.Columns[widest].Width = Math.Max(90, list.ClientSize.Width - others - 2);
            };
        }

        private static void Text(Graphics g, string text, Font font, Rectangle bounds, Color colour, HorizontalAlignment align)
        {
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        (align == HorizontalAlignment.Right ? TextFormatFlags.Right
                         : align == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
            TextRenderer.DrawText(g, text, font, Rectangle.Inflate(bounds, -8, 0), colour, flags);
        }
    }

    public enum ButtonKind { Primary, Secondary, Danger, Navigation }

    /// <summary>A rounded flat button. It is still a Button, so keyboard and screen readers work as usual.</summary>
    public class FlatButton : Button
    {
        private bool _hover, _current;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ButtonKind Kind { get; set; } = ButtonKind.Secondary;

        /// <summary>The page now shown, for navigation buttons.</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Current { get => _current; set { _current = value; Invalidate(); } }

        /// <summary>Drawn left of a navigation button's text.</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public NavIcon Icon { get; set; }

        public FlatButton()
        {
            Font = Theme.Strong;
            MinimumSize = new Size(0, 36);
            Padding = new Padding(10, 2, 10, 2);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var parent = Parent?.BackColor ?? Theme.Card;
            g.Clear(parent);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color back, text, edge = Color.Empty;
            switch (Kind)
            {
                case ButtonKind.Primary: back = Theme.Accent; text = Color.White; break;
                case ButtonKind.Danger: back = Theme.Danger; text = Color.White; break;
                case ButtonKind.Navigation:
                    back = Current ? Theme.Accent : _hover ? Color.FromArgb(31, 64, 70) : parent;
                    text = Current ? Color.White : Theme.SideText;
                    break;
                default: back = Theme.Card; text = Theme.Ink; edge = Color.FromArgb(203, 210, 218); break;
            }
            if (!Enabled) { back = Theme.Line; text = Theme.Muted; edge = Color.Empty; }
            else if (_hover && Kind != ButtonKind.Navigation) back = Kind == ButtonKind.Secondary ? Theme.Page : ControlPaint.Dark(back, 0.02f);

            var area = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Round(area, 6))
            {
                using (var brush = new SolidBrush(back)) g.FillPath(brush, path);
                if (edge != Color.Empty) using (var pen = new Pen(edge)) g.DrawPath(pen, path);
                if (Focused && ShowFocusCues) using (var pen = new Pen(Theme.Ink) { DashStyle = DashStyle.Dot }) g.DrawPath(pen, path);
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                        (Kind == ButtonKind.Navigation ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
            var words = Rectangle.Inflate(area, Kind == ButtonKind.Navigation ? -14 : -4, 0);
            if (Icon != NavIcon.None)
            {
                NavIcons.Draw(g, Icon, 12, (Height - 16) / 2, text);
                words = new Rectangle(38, 0, Width - 42, Height - 1);
            }
            TextRenderer.DrawText(g, Text, Font, words, text, flags);
        }
    }

    /// <summary>A white box with a thin rounded edge.</summary>
    public class CardPanel : Panel
    {
        public CardPanel()
        {
            BackColor = Theme.Card;
            Padding = new Padding(10);
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? Theme.Page);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), 8))
            {
                using (var brush = new SolidBrush(Theme.Card)) e.Graphics.FillPath(brush, path);
                using (var pen = new Pen(Theme.Line)) e.Graphics.DrawPath(pen, path);
            }
        }
    }
}
