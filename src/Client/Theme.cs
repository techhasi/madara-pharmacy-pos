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
        public static readonly Color Line = Color.FromArgb(230, 234, 238);
        public static readonly Color Ink = Color.FromArgb(23, 32, 42);
        public static readonly Color Muted = Color.FromArgb(105, 117, 132);
        public static readonly Color Accent = Color.FromArgb(18, 181, 191);
        /// <summary>The accent for text on white or soft teal, where the bright one is too pale to read.</summary>
        public static readonly Color AccentDark = Color.FromArgb(7, 122, 132);
        public static readonly Color AccentSoft = Color.FromArgb(224, 247, 248);
        public static readonly Color Danger = Color.FromArgb(196, 53, 53);
        public static readonly Color Good = Color.FromArgb(21, 128, 61);
        public static readonly Color Warning = Color.FromArgb(194, 101, 0);
        public static readonly Color Side = Color.White;
        public static readonly Color SideText = Color.FromArgb(62, 72, 86);

        public static readonly Font Body = new Font("Segoe UI", 10f);
        public static readonly Font Small = new Font("Segoe UI", 9f);
        public static readonly Font Strong = new Font("Segoe UI Semibold", 10f);
        public static readonly Font Input = new Font("Segoe UI", 11f);
        public static readonly Font Heading = new Font("Segoe UI Semibold", 14f);
        public static readonly Font PageTitle = new Font("Segoe UI Semibold", 18f);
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

        /// <summary>Gives the label the first (largest) of the fonts at which its text fits, so nothing is cut off.</summary>
        public static void Fit(Label label, params Font[] fonts)
        {
            bool busy = false;
            void Apply()
            {
                // changing a label's font resets its size for a moment; that resize must not choose again
                if (busy) return;
                var room = new Size(Math.Max(1, label.ClientSize.Width), int.MaxValue);
                int height = label.ClientSize.Height;
                var font = fonts.FirstOrDefault(f =>
                {
                    var size = TextRenderer.MeasureText(label.Text, f, room, TextFormatFlags.WordBreak);
                    return size.Width <= room.Width && size.Height <= height;
                }) ?? fonts[fonts.Length - 1];
                if (ReferenceEquals(label.Font, font)) return;
                busy = true;
                label.Font = font;
                label.Parent?.PerformLayout(label, "Font");
                busy = false;
            }
            label.TextChanged += (s, e) => Apply();
            label.SizeChanged += (s, e) => Apply();
            Apply();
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

        /// <summary>
        /// Refits after a resize, once the list has settled: a resize also happens while Windows is still creating
        /// the list, when its rows cannot be read.
        /// </summary>
        public static void KeepColumnsFitted(ListView list)
            => list.SizeChanged += (s, e) => { if (list.IsHandleCreated) list.BeginInvoke((Action)(() => FitColumns(list))); };

        /// <summary>
        /// Every column after the first is at least as wide as its widest text, or as designed when there is room;
        /// the first takes the rest, so figures are never cut off.
        /// </summary>
        public static void FitColumns(ListView list)
        {
            if (list.Width <= 0 || list.Columns.Count == 0) return;
            // room for the vertical scrollbar is always kept: it can appear without any resize
            int room = list.Width - SystemInformation.VerticalScrollBarWidth - 4;
            var columns = list.Columns.Cast<ColumnHeader>().ToArray();
            var need = columns.Select((column, i) => list.Items.Cast<ListViewItem>()
                .Select(row => TextRenderer.MeasureText(row.SubItems[i].Text, Body).Width)
                .Concat(new[] { TextRenderer.MeasureText(column.Text.ToUpperInvariant(), Small).Width })
                .Max() + 18).ToArray();
            var designed = columns.Select((column, i) => Math.Max(need[i], column.Tag as int? ?? 0)).ToArray();
            var widths = designed.Sum() <= room ? designed : need;
            for (int i = 1; i < columns.Length; i++) columns[i].Width = widths[i];
            columns[0].Width = Math.Max(90, room - widths.Skip(1).Sum());
        }

        private static void Text(Graphics g, string text, Font font, Rectangle bounds, Color colour, HorizontalAlignment align)
        {
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        (align == HorizontalAlignment.Right ? TextFormatFlags.Right
                         : align == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
            TextRenderer.DrawText(g, text, font, Rectangle.Inflate(bounds, -8, 0), colour, flags);
        }
    }

    public enum ButtonKind { Primary, Secondary, Danger, Navigation, Tile, Soft, Key, IconOnly }

    /// <summary>A rounded flat button. It is still a Button, so keyboard and screen readers work as usual.</summary>
    public class FlatButton : Button
    {
        private bool _hover, _current;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ButtonKind Kind { get; set; } = ButtonKind.Secondary;

        /// <summary>The page or choice now selected, for navigation buttons and tiles.</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Current { get => _current; set { _current = value; Invalidate(); } }

        /// <summary>Drawn left of a navigation button's or tile's text, or alone on an icon button.</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public NavIcon Icon { get; set; }

        public FlatButton()
        {
            Font = Theme.Strong;
            MinimumSize = new Size(0, 36);
            Padding = new Padding(10, 2, 10, 2);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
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
                    back = Current ? Theme.AccentSoft : _hover ? Theme.Page : parent;
                    text = Current ? Theme.AccentDark : Theme.SideText;
                    break;
                case ButtonKind.Tile:
                    back = Current || _hover ? Theme.AccentSoft : Theme.Card;
                    text = Current ? Theme.AccentDark : Theme.Ink;
                    edge = Current ? Theme.Accent : Theme.Line;
                    break;
                case ButtonKind.Soft: back = Theme.AccentSoft; text = Theme.AccentDark; break;
                case ButtonKind.Key:
                case ButtonKind.IconOnly:
                    back = _hover ? Theme.AccentSoft : Theme.Card;
                    text = Theme.Ink;
                    edge = Color.FromArgb(218, 224, 230);
                    break;
                default:
                    back = _hover ? Theme.AccentSoft : Theme.Card;
                    text = Theme.AccentDark;
                    edge = Theme.Accent;
                    break;
            }
            if (!Enabled) { back = Theme.Line; text = Theme.Muted; edge = Color.Empty; }
            else if (_hover && (Kind == ButtonKind.Primary || Kind == ButtonKind.Danger)) back = ControlPaint.Dark(back, 0.02f);

            float thick = Kind == ButtonKind.Secondary ? 1.5f : 1f;
            var area = thick > 1 ? new Rectangle(1, 1, Width - 3, Height - 3) : new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Round(area, Math.Max(1, Math.Min(8, area.Height / 2))))
            {
                using (var brush = new SolidBrush(back)) g.FillPath(brush, path);
                if (edge != Color.Empty) using (var line = new Pen(edge, thick)) g.DrawPath(line, path);
                if (Focused && ShowFocusCues) using (var dots = new Pen(Theme.Ink) { DashStyle = DashStyle.Dot }) g.DrawPath(dots, path);
            }

            if (Kind == ButtonKind.IconOnly)
            {
                NavIcons.Draw(g, Icon, (Width - 16) / 2, (Height - 16) / 2, text);
                return;
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                        (Kind == ButtonKind.Navigation ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
            var words = Rectangle.Inflate(area, Kind == ButtonKind.Navigation ? -12 : -4, 0);
            if (Kind == ButtonKind.Navigation && Icon != NavIcon.None)
            {
                NavIcons.Draw(g, Icon, 12, (Height - 16) / 2, text);
                if (Width < 80) return;        // the side menu is folded to icons
                words = new Rectangle(38, 0, Width - 42, Height - 1);
            }
            else if (Icon != NavIcon.None)
            {
                // the icon and the words sit together in the middle
                int wide = TextRenderer.MeasureText(g, Text, Font).Width, left = Math.Max(6, (Width - wide - 32) / 2);
                var state = g.Save();
                g.TranslateTransform(left, (Height - 24) / 2);
                g.ScaleTransform(1.5f, 1.5f);
                NavIcons.Draw(g, Icon, 0, 0, text);
                g.Restore(state);
                words = new Rectangle(left + 32, 0, Width - left - 32, Height - 1);
                flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
            }
            TextRenderer.DrawText(g, Text, Font, words, text, flags);
        }
    }

    /// <summary>A white (or tinted) box with rounded corners and a very faint edge.</summary>
    public class CardPanel : Panel
    {
        private Color _tint = Theme.Card;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color Tint { get => _tint; set { _tint = value; BackColor = value; Invalidate(); } }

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
            using (var path = Theme.Round(new Rectangle(0, 0, Math.Max(25, Width - 1), Math.Max(25, Height - 1)), 12))
            {
                using (var brush = new SolidBrush(Tint)) e.Graphics.FillPath(brush, path);
                if (Tint == Theme.Card) using (var pen = new Pen(Theme.Line)) e.Graphics.DrawPath(pen, path);
            }
        }
    }

    /// <summary>A filled rounded box round a borderless text box or a drop-down. The input keeps its own type.</summary>
    public class InputBox : Panel
    {
        private readonly Control _input;

        public InputBox(Control input)
        {
            _input = input;
            DoubleBuffered = true;
            ResizeRedraw = true;
            Height = 36;
            Margin = new Padding(3);
            Cursor = Cursors.IBeam;
            if (input is TextBox box) box.BorderStyle = BorderStyle.None;
            input.Dock = DockStyle.None;
            input.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            Controls.Add(input);
            input.Enter += (s, e) => Invalidate();
            input.Leave += (s, e) => Invalidate();
            Click += (s, e) => input.Focus();
        }

        /// <summary>Grey on a white card, white on the grey page.</summary>
        private Color Fill => Parent?.BackColor.ToArgb() == Theme.Page.ToArgb() ? Theme.Card : Theme.Page;

        private void Tint() => _input.BackColor = Fill;

        protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); Tint(); }
        protected override void OnParentBackColorChanged(EventArgs e) { base.OnParentBackColorChanged(e); Tint(); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            _input.SetBounds(10, Math.Max(0, (Height - _input.Height) / 2), Math.Max(10, Width - 20), _input.Height);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? Theme.Card);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (_input.BackColor != Fill) Tint();
            using (var path = Theme.Round(new Rectangle(0, 0, Math.Max(17, Width - 1), Math.Max(17, Height - 1)), 8))
            {
                using (var brush = new SolidBrush(Fill)) e.Graphics.FillPath(brush, path);
                if (_input.Focused) using (var pen = new Pen(Theme.Accent, 1.5f)) e.Graphics.DrawPath(pen, path);
            }
        }
    }

    /// <summary>A small caption above a filled input.</summary>
    public class FieldPanel : Panel
    {
        public FieldPanel(string caption, Control input, int width)
        {
            Size = new Size(width, 56);
            Margin = new Padding(4, 2, 4, 4);
            Controls.Add(new InputBox(input) { Dock = DockStyle.Fill });
            Controls.Add(new Label { Text = caption, Dock = DockStyle.Top, Height = 20, Font = Theme.Small, ForeColor = Theme.Muted, AutoEllipsis = true, UseMnemonic = false });
        }
    }
}
