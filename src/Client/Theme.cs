using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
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
        public static readonly Color Muted = Color.FromArgb(88, 99, 113);
        /// <summary>The brand teal, deep enough that white words on it (main buttons) read at 4.5:1 or better.</summary>
        public static readonly Color Accent = Color.FromArgb(7, 122, 132);
        /// <summary>The accent for text on white or soft teal.</summary>
        public static readonly Color AccentDark = Color.FromArgb(7, 122, 132);
        public static readonly Color AccentSoft = Color.FromArgb(224, 247, 248);
        public static readonly Color Danger = Color.FromArgb(196, 53, 53);
        public static readonly Color Good = Color.FromArgb(21, 128, 61);
        public static readonly Color Warning = Color.FromArgb(166, 86, 0);
        public static readonly Color Side = Color.White;
        public static readonly Color SideText = Color.FromArgb(62, 72, 86);

        public static readonly Font Body = Px("Segoe UI", 10f);
        public static readonly Font Small = Px("Segoe UI", 9f);
        public static readonly Font Strong = Px("Segoe UI Semibold", 10f);
        public static readonly Font Input = Px("Segoe UI", 11f);
        public static readonly Font Heading = Px("Segoe UI Semibold", 14f);
        public static readonly Font PageTitle = Px("Segoe UI Semibold", 18f);
        public static readonly Font Figure = Px("Segoe UI Semibold", 24f);

        /// <summary>
        /// A screen font of the size <paramref name="points"/> has at 96 DPI, fixed in pixels. Every screen is laid out in
        /// pixels, so words must not grow by themselves on a PC set to 125%. Not for printing.
        /// </summary>
        public static Font Px(string family, float points, FontStyle style = FontStyle.Regular)
            => new Font(family, points * 96f / 72f, style, GraphicsUnit.Pixel);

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
                    // an amount of money stays on one line with its "Rs"
                    foreach (var line in label.Text.Split('\n'))
                    {
                        int money = line.IndexOf("Rs ", StringComparison.Ordinal);
                        if (money < 0) continue;
                        if (TextRenderer.MeasureText(line.Substring(money), f).Width > room.Width) return false;
                        // words before it: a line that wraps must not wrap between the "Rs" and the figure
                        if (money > 0 && TextRenderer.MeasureText(line, f).Width > room.Width
                            && TextRenderer.MeasureText(line.Substring(0, money + 2), f).Width <= room.Width) return false;
                    }
                    return size.Width <= room.Width && size.Height <= height;
                }) ?? fonts[fonts.Length - 1];
                if (ReferenceEquals(label.Font, font)) return;
                busy = true;
                var was = label.Size;
                label.Font = font;
                label.Parent?.PerformLayout(label, "Font");
                // the reset can outlast that layout, leaving a docked label 23 px high with only the top of its figure showing
                if (label.Dock != DockStyle.None && label.Size != was)
                {
                    label.Size = was;
                    label.Parent?.PerformLayout();
                }
                busy = false;
            }
            label.TextChanged += (s, e) => Apply();
            label.SizeChanged += (s, e) => Apply();
            Apply();
        }

        // row tints for states; all light enough for dark text
        public static readonly Color TintRed = Color.FromArgb(250, 204, 204);
        public static readonly Color TintOrange = Color.FromArgb(253, 221, 178);
        public static readonly Color TintYellow = Color.FromArgb(252, 240, 168);
        public static readonly Color TintGreen = Color.FromArgb(214, 238, 188);
        public static readonly Color TintTeal = Color.FromArgb(198, 235, 238);
        public static readonly Color TintViolet = Color.FromArgb(226, 217, 247);
        public static readonly Color TintGrey = Color.FromArgb(227, 230, 234);
        private static readonly Color GridLine = Color.FromArgb(198, 207, 216), Stripe = Color.FromArgb(244, 249, 250);

        // one per expiry band, nearest first; further bands stay grey
        private static readonly Color[] BandTints = { TintOrange, TintYellow, TintGreen, TintTeal, TintGrey };

        /// <summary>The tint of the n-th expiry band (0 is the nearest); grey for none or beyond the last tint.</summary>
        public static Color BandTint(int at) => at < 0 ? TintGrey : BandTints[Math.Min(at, BandTints.Length - 1)];

        /// <summary>How many bands have a tint of their own.</summary>
        public static int TintedBands => BandTints.Length;

        /// <summary>Red when expired or under 7 days, otherwise the tint of the shop's band (ascending days).</summary>
        public static Color ExpiryBandTint(int days, IReadOnlyList<int> bands)
        {
            if (days < 7) return TintRed;
            for (int i = 0; i < bands.Count; i++)
                if (days <= bands[i]) return BandTint(i);
            return TintGrey;
        }

        /// <summary>
        /// Shows a button's keyboard shortcut as a small badge at its right side and returns the button, so it can wrap
        /// Make.Button: <c>Theme.KeyHint(Make.Button("Save", ...), "F5")</c>, or <c>Theme.KeyHint(existing, "Esc")</c>.
        /// The button's Text stays the plain words. It only draws the hint: the screen's HandleKey still does the work,
        /// so give only keys that really act on that screen. The button must be a FlatButton (all Make.Button ones are).
        /// </summary>
        public static T KeyHint<T>(T button, string key) where T : Button
        {
            ((FlatButton)(Button)button).Key = key;
            return button;
        }

        /// <summary>What a list looks like and how it is sorted.</summary>
        private class ListState
        {
            public bool Sortable, Stock, Sorting;
            public int Column = -1, Direction;
            public ListViewItem[] Loaded = new ListViewItem[0];
        }

        private static readonly ConditionalWeakTable<ListView, ListState> States = new ConditionalWeakTable<ListView, ListState>();
        private static ListState State(ListView list) => States.GetOrCreateValue(list);

        /// <summary>For lists of stock by state: a strong header, gridlines, compact rows and alternate shading.</summary>
        public static void StockList(ListView list)
        {
            State(list).Stock = true;
            list.SmallImageList = new ImageList { ImageSize = new Size(1, 24) };
        }

        /// <summary>
        /// A click on a column header sorts ascending, the next descending, the third goes back to the order loaded.
        /// A screen calls <see cref="ApplySort"/> after filling the list.
        /// </summary>
        public static void EnableSort(ListView list)
        {
            var state = State(list);
            if (state.Sortable) return;
            state.Sortable = true;
            list.HeaderStyle = ColumnHeaderStyle.Clickable;
            list.ColumnClick += OnColumnClick;
        }

        /// <summary>For lists whose rows are edited by position, such as the sale cart.</summary>
        public static void DisableSort(ListView list)
        {
            State(list).Sortable = false;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.ColumnClick -= OnColumnClick;
        }

        private static void OnColumnClick(object sender, ColumnClickEventArgs e)
        {
            var list = (ListView)sender;
            var state = State(list);
            (state.Column, state.Direction) = GridSort.Next(state.Column, state.Direction, e.Column);
            ApplySort(list);
            list.Invalidate(true);
        }

        /// <summary>True while rows are being moved, when selection events are not the user's doing.</summary>
        public static bool Sorting(ListView list) => State(list).Sorting;

        /// <summary>Back to the loaded order, for a new search whose first row must be the best match.</summary>
        public static void ResetSort(ListView list)
        {
            var state = State(list);
            state.Column = -1;
            state.Direction = 0;
            state.Loaded = new ListViewItem[0];
            list.Invalidate(true);
        }

        /// <summary>Puts the rows in the chosen order. Rows added since the last call are taken as the loaded order.</summary>
        public static void ApplySort(ListView list)
        {
            var state = State(list);
            if (!state.Sortable) return;
            if (state.Loaded.Length != list.Items.Count || state.Loaded.Any(i => i.ListView != list))
                state.Loaded = list.Items.Cast<ListViewItem>().ToArray();
            var wanted = state.Loaded;
            if (state.Direction != 0)
                wanted = GridSort.Order(state.Loaded.Select(i => i.SubItems.Count > state.Column ? i.SubItems[state.Column].Text : "").ToList(), state.Direction)
                    .Select(n => state.Loaded[n]).ToArray();
            if (wanted.SequenceEqual(list.Items.Cast<ListViewItem>())) return;

            var selected = list.SelectedItems.Cast<ListViewItem>().ToArray();
            state.Sorting = true;
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(wanted);
            foreach (var row in selected) row.Selected = true;
            list.EndUpdate();
            state.Sorting = false;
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
                var state = State(list);
                using (var back = new SolidBrush(state.Stock ? AccentDark : Page)) e.Graphics.FillRectangle(back, e.Bounds);
                if (state.Stock)
                    using (var pen = new Pen(GridLine)) e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom);
                var colour = state.Stock ? Color.White : Muted;
                var words = e.Bounds;
                if (state.Sortable && state.Direction != 0 && state.Column == e.ColumnIndex)
                {
                    // the arrow sits on the side away from the text
                    bool right = e.Header.TextAlign == HorizontalAlignment.Right;
                    int x = right ? e.Bounds.Left + 4 : e.Bounds.Right - 12, y = e.Bounds.Top + e.Bounds.Height / 2;
                    int tip = state.Direction > 0 ? -3 : 3;
                    using (var brush = new SolidBrush(colour))
                        e.Graphics.FillPolygon(brush, new[] { new Point(x, y - tip), new Point(x + 8, y - tip), new Point(x + 4, y + tip) });
                    words = new Rectangle(e.Bounds.Left + (right ? 10 : 0), e.Bounds.Top, e.Bounds.Width - 10, e.Bounds.Height);
                }
                Text(e.Graphics, e.Header.Text.ToUpperInvariant(), Small, words, colour, e.Header.TextAlign);
            };
            list.DrawItem += (s, e) => { };         // every cell is drawn below
            list.DrawSubItem += (s, e) =>
            {
                var state = State(list);
                bool selected = e.Item.Selected;
                bool tinted = e.Item.BackColor.ToArgb() != list.BackColor.ToArgb();
                var fill = tinted ? (selected ? ControlPaint.Dark(e.Item.BackColor, 0.02f) : e.Item.BackColor)
                    : selected ? AccentSoft : state.Stock && e.ItemIndex % 2 == 1 ? Stripe : Card;
                using (var back = new SolidBrush(fill)) e.Graphics.FillRectangle(back, e.Bounds);
                using (var pen = new Pen(state.Stock ? GridLine : Line))
                {
                    e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                    if (state.Stock) e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom);
                }
                // the selected row on a tint is marked at its left edge, so its state colour stays
                if (selected && tinted && e.ColumnIndex == 0)
                    using (var mark = new SolidBrush(AccentDark)) e.Graphics.FillRectangle(mark, e.Bounds.Left, e.Bounds.Top, 5, e.Bounds.Height);
                var colour = e.Item.ForeColor == SystemColors.WindowText ? Ink : e.Item.ForeColor;
                Text(e.Graphics, e.SubItem.Text, Body, e.Bounds, colour, e.Header.TextAlign);
            };

            // the widest column takes up whatever width is left
            int[] designed = null;
            int seen = -1;
            bool fitting = false;
            list.SizeChanged += (s, e) =>
            {
                // also raised when a scrollbar comes or goes: a horizontal one changes only the height, and
                // answering that by resizing a column brings and takes it away again for ever
                // resizing a column can bring a scrollbar, which raises this again inside itself: never answer that one
                if (fitting || list.Columns.Count == 0 || list.ClientSize.Width == seen) return;
                seen = list.ClientSize.Width;
                designed = designed ?? list.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
                int widest = Array.IndexOf(designed, designed.Max());
                int others = designed.Where((w, i) => i != widest).Sum();
                fitting = true;
                try { list.Columns[widest].Width = Math.Max(90, list.ClientSize.Width - others - 2); }
                finally { fitting = false; }
            };
        }

        /// <summary>
        /// Refits after a resize, once the list has settled: a resize also happens while Windows is still creating
        /// the list, when its rows cannot be read.
        /// </summary>
        public static void KeepColumnsFitted(ListView list) => OnResize(list, () => FitColumns(list));

        /// <summary>
        /// Runs a column fit when the list itself is resized. Not when only its scrollbars come or go, which the
        /// fit can cause: answering that would never end.
        /// </summary>
        public static void OnResize(ListView list, Action fit)
        {
            var seen = Size.Empty;
            list.SizeChanged += (s, e) =>
            {
                if (!list.IsHandleCreated || list.Size == seen) return;
                seen = list.Size;
                list.BeginInvoke(fit);
            };
        }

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
                .Concat(new[] { TextRenderer.MeasureText(column.Text.ToUpperInvariant(), Small).Width + (State(list).Sortable ? 10 : 0) })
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

    /// <summary>The typed ordering behind <see cref="Theme.EnableSort"/>.</summary>
    internal static class GridSort
    {
        /// <summary>Direction is 1 up, -1 down, 0 as loaded (column -1).</summary>
        internal static (int Column, int Direction) Next(int column, int direction, int clicked)
            => clicked != column || direction == 0 ? (clicked, 1) : direction == 1 ? (clicked, -1) : (-1, 0);

        /// <summary>The positions of the cells in sorted order. Blanks are last either way; equal cells keep their order.</summary>
        internal static int[] Order(IReadOnlyList<string> cells, int direction)
        {
            var keys = cells.Select(Key).ToList();
            var all = Enumerable.Range(0, keys.Count);
            var filled = all.Where(i => keys[i] != null);
            var comparer = Comparer<SortKey>.Create((a, b) => a.CompareTo(b));
            filled = direction < 0 ? filled.OrderByDescending(i => keys[i], comparer) : filled.OrderBy(i => keys[i], comparer);
            return filled.Concat(all.Where(i => keys[i] == null)).ToArray();
        }

        private static readonly string[] Dates = { "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "MMMM yyyy", "ddd d MMM yyyy", "d MMM yyyy" };

        private class SortKey : IComparable<SortKey>
        {
            public int Kind;            // numbers, then dates, then words
            public decimal Number;
            public string Words;

            public int CompareTo(SortKey other)
                => Kind != other.Kind ? Kind.CompareTo(other.Kind) : Kind == 2 ? Natural(Words, other.Words) : Number.CompareTo(other.Number);
        }

        /// <summary>The value a cell stands for. The screens write money, quantities and dates in fixed forms; decimal keeps cents exact.</summary>
        private static SortKey Key(string cell)
        {
            string text = (cell ?? "").Trim();
            if (text == "" || text == "-" || text == "never") return null;
            if (text == "Already expired") return new SortKey { Kind = 1 };

            var band = Regex.Match(text, @"^(\d+)-\d+ days$");
            if (decimal.TryParse(band.Success ? band.Groups[1].Value : text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
                return new SortKey { Kind = 0, Number = number };

            string date = text.StartsWith("Week from ", StringComparison.Ordinal) ? text.Substring(10) : text;
            if (DateTime.TryParseExact(date, Dates, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return new SortKey { Kind = 1, Number = day.Ticks };
            return new SortKey { Kind = 2, Words = text };
        }

        /// <summary>Text with the digits in it compared as numbers: T1-9 before T1-10.</summary>
        private static int Natural(string a, string b)
        {
            var x = Regex.Split(a, @"(\d+)");
            var y = Regex.Split(b, @"(\d+)");
            for (int i = 0; i < x.Length && i < y.Length; i++)
            {
                int by;
                if (i % 2 == 1)
                {
                    string m = x[i].TrimStart('0'), n = y[i].TrimStart('0');
                    by = m.Length != n.Length ? m.Length.CompareTo(n.Length) : string.CompareOrdinal(m, n);
                }
                else by = string.Compare(x[i], y[i], StringComparison.CurrentCultureIgnoreCase);
                if (by != 0) return by;
            }
            return x.Length.CompareTo(y.Length);
        }
    }

    /// <summary>The key to the row colours, above a list.</summary>
    public class Legend : FlowLayoutPanel
    {
        public Legend(params (Color Tint, string Text)[] entries)
        {
            Dock = DockStyle.Top;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(0, 0, 0, 4);
            Show(entries);
        }

        public void Show(params (Color Tint, string Text)[] entries)
        {
            foreach (var old in Controls.Cast<Control>().ToArray()) old.Dispose();
            foreach (var (tint, text) in entries)
                Controls.Add(new Label
                {
                    Text = text, AutoSize = true, BackColor = tint, ForeColor = Theme.Ink, Font = Theme.Small,
                    Margin = new Padding(0, 0, 6, 2), Padding = new Padding(8, 3, 8, 3), UseMnemonic = false
                });
        }
    }

    public enum ButtonKind { Primary, Secondary, Danger, Navigation, Tile, Soft, Key, IconOnly, Alert }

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

        private static readonly Font KeyFont = Theme.Px("Segoe UI", 8f);
        private string _key;

        /// <summary>The keyboard shortcut shown in a badge; set it with <see cref="Theme.KeyHint"/>.</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Key
        {
            get => _key;
            set
            {
                _key = value;
                // a grow-only button counts its present width as preferred, so the badge would widen it at every layout
                if (!string.IsNullOrEmpty(value)) AutoSizeMode = AutoSizeMode.GrowAndShrink;
                Parent?.PerformLayout(this, "Text");
                Invalidate();
            }
        }

        private int BadgeWidth => string.IsNullOrEmpty(_key) ? 0 : TextRenderer.MeasureText(_key, KeyFont).Width + 2;

        public override Size GetPreferredSize(Size proposedSize)
        {
            var size = base.GetPreferredSize(proposedSize);
            if (BadgeWidth > 0) size.Width += BadgeWidth + 6;
            return size;
        }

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
                case ButtonKind.Alert: back = Theme.TintRed; text = Theme.Ink; edge = Theme.Danger; break;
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
            // the key badge sits at the right; the words and icon take what is left of it
            int room = Width;
            if (BadgeWidth > 0)
            {
                bool solid = Enabled && (Kind == ButtonKind.Primary || Kind == ButtonKind.Danger);
                var badge = new Rectangle(Width - BadgeWidth - 5, (Height - 18) / 2, BadgeWidth, 18);
                using (var path = Theme.Round(badge, 4))
                using (var brush = new SolidBrush(solid ? Color.FromArgb(60, 0, 0, 0) : !Enabled || back == Theme.Page || back == Theme.AccentSoft ? Theme.Card : Theme.Page))
                    g.FillPath(brush, path);
                TextRenderer.DrawText(g, _key, KeyFont, badge, solid ? Color.White : Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
                room = badge.Left - 2;
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                        (Kind == ButtonKind.Navigation ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
            var words = Rectangle.Inflate(area, Kind == ButtonKind.Navigation ? -12 : -4, 0);
            if (room < Width)
            {
                words = new Rectangle(words.Left, words.Top, Math.Max(1, room - words.Left), words.Height);
                flags |= TextFormatFlags.EndEllipsis;
            }
            if (Kind == ButtonKind.Navigation && Icon != NavIcon.None)
            {
                NavIcons.Draw(g, Icon, 12, (Height - 16) / 2, text);
                if (Width < 80) return;        // the side menu is folded to icons
                words = new Rectangle(38, 0, Width - 42, Height - 1);
            }
            else if (Icon != NavIcon.None)
            {
                // the icon and the words sit together in the middle
                int wide = TextRenderer.MeasureText(g, Text, Font).Width, left = Math.Max(6, (room - wide - 32) / 2);
                var state = g.Save();
                g.TranslateTransform(left, (Height - 24) / 2);
                g.ScaleTransform(1.5f, 1.5f);
                NavIcons.Draw(g, Icon, 0, 0, text);
                g.Restore(state);
                words = new Rectangle(left + 32, 0, room - left - 32, Height - 1);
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
