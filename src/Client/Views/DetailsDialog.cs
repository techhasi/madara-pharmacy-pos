using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Madara.Client.Views
{
    /// <summary>One record to be read: a title, label and value pairs, and optionally sections and line items.</summary>
    public class DetailSheet
    {
        internal class Part
        {
            public string Heading;
            public readonly List<(string Label, string Value)> Fields = new List<(string, string)>();
            public string Words;
            /// <summary>"Title", or "Title:r" for right-aligned figures.</summary>
            public string[] Columns;
            public readonly List<string[]> Rows = new List<string[]>();
        }

        internal readonly string Title;
        internal readonly List<Part> Parts = new List<Part> { new Part() };
        /// <summary>Words of the Print button; null for records that are not printed.</summary>
        internal string PrintText;
        /// <summary>Holds patient details, which are not to be copied off the screen.</summary>
        internal bool Confidential;

        public DetailSheet(string title) { Title = title; }

        private Part Last => Parts[Parts.Count - 1];
        private static string Words(object value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

        public DetailSheet Patient() { Confidential = true; return this; }
        public DetailSheet Field(string label, object value) { Last.Fields.Add((label, Words(value))); return this; }
        public DetailSheet Section(string heading) { Parts.Add(new Part { Heading = heading }); return this; }
        public DetailSheet Text(string words) { Last.Words = words; return this; }
        public DetailSheet Columns(params string[] columns) { Last.Columns = columns; return this; }
        public DetailSheet Row(params object[] cells) { Last.Rows.Add(cells.Select(Words).ToArray()); return this; }

        internal static string Name(string column) => column.Split(':')[0];

        /// <summary>What Copy puts on the clipboard.</summary>
        internal string ToText()
        {
            var text = new StringBuilder(Title).AppendLine();
            foreach (var part in Parts)
            {
                if (part.Heading != null) text.AppendLine().AppendLine(part.Heading);
                foreach (var (label, value) in part.Fields) text.AppendLine($"{label}: {value}");
                if (part.Words != null) text.AppendLine(part.Words);
                if (part.Columns == null) continue;
                text.AppendLine(string.Join("\t", part.Columns.Select(Name)));
                foreach (var row in part.Rows) text.AppendLine(string.Join("\t", row));
            }
            return text.ToString();
        }
    }

    /// <summary>Shows a <see cref="DetailSheet"/>. Esc or Enter closes it.</summary>
    internal class DetailsDialog : Form
    {
        private const int Narrowest = 440, Widest = 760;
        private readonly DetailSheet _sheet;
        internal readonly FlatButton CloseButton, CopyButton, PrintButton;
        private readonly List<DataGridView> _grids = new List<DataGridView>();
        private readonly Control _body, _buttons;
        private readonly Panel _scroll;
        private readonly int _width;

        public static bool ShowSheet(DetailSheet sheet)
        {
            using (var form = new DetailsDialog(sheet)) return form.ShowDialog() == DialogResult.Yes;
        }

        internal DetailsDialog(DetailSheet sheet)
        {
            _sheet = sheet;
            Text = "Madara POS";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;       // pixels and pixel fonts, as the screens
            BackColor = Theme.Card;
            ForeColor = Theme.Ink;
            Font = Theme.Body;

            int Wide(string text, Font font) => TextRenderer.MeasureText(text, font).Width;
            var fields = sheet.Parts.SelectMany(p => p.Fields).ToList();
            // one label column for the whole sheet, so the values line up from section to section
            int labels = fields.Count == 0 ? 0 : fields.Max(f => Wide(f.Label, Theme.Body)) + 20;
            var grids = sheet.Parts.Where(p => p.Columns != null).ToDictionary(p => p, p => p.Columns.Select((c, i) =>
                Math.Max(Wide(DetailSheet.Name(c).ToUpperInvariant(), Theme.Small), p.Rows.Select(r => Wide(r[i], Theme.Body)).DefaultIfEmpty(0).Max()) + 20).ToArray());
            int width = Math.Min(Widest, Math.Max(Narrowest,
                grids.Values.Select(w => w.Sum() + SystemInformation.VerticalScrollBarWidth + 4).DefaultIfEmpty(0).Max()));

            var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) };
            Label Line(string text, Font font, Color colour, Padding margin, int room) => new Label
            { Text = text, Font = font, ForeColor = colour, AutoSize = true, MaximumSize = new Size(room, 0), Margin = margin, UseMnemonic = false };
            body.Controls.Add(Line(sheet.Title, Theme.Heading, Theme.Ink, new Padding(0, 0, 0, 10), width));
            foreach (var part in sheet.Parts)
            {
                if (part.Heading != null) body.Controls.Add(Line(part.Heading, Theme.Strong, Theme.AccentDark, new Padding(0, 12, 0, 6), width));
                if (part.Fields.Count > 0)
                {
                    var pairs = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) };
                    pairs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labels));
                    pairs.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                    foreach (var (label, value) in part.Fields)
                    {
                        pairs.Controls.Add(Line(label, Theme.Body, Theme.Muted, new Padding(0, 0, 0, 5), labels));
                        pairs.Controls.Add(Line(value == "" ? "-" : value, Theme.Body, Theme.Ink, new Padding(0, 0, 0, 5), width - labels));
                    }
                    body.Controls.Add(pairs);
                }
                if (part.Words != null) body.Controls.Add(Line(part.Words, Theme.Body, Theme.Ink, new Padding(0, 0, 0, 4), width));
                if (part.Columns != null)
                {
                    var grid = Grid(part, grids[part], width);
                    _grids.Add(grid);
                    body.Controls.Add(grid);
                }
            }

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 60, Padding = new Padding(16, 8, 16, 8) };
            CloseButton = new FlatButton { Text = "Close", Kind = ButtonKind.Primary, Width = 120, Key = "Esc", DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(CloseButton);
            if (!sheet.Confidential)
            {
                CopyButton = new FlatButton { Text = "Copy", Width = 110 };
                CopyButton.Click += (s, e) => Clipboard.SetText(_sheet.ToText());
                buttons.Controls.Add(CopyButton);
            }
            if (sheet.PrintText != null)
            {
                PrintButton = new FlatButton { Text = sheet.PrintText, Width = 130, DialogResult = DialogResult.Yes };
                buttons.Controls.Add(PrintButton);
            }

            var scroll = _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            _body = body;
            _width = width;
            _buttons = buttons;
            body.Location = new Point(20, 18);
            scroll.Controls.Add(body);
            Controls.Add(scroll);
            Controls.Add(buttons);
            AcceptButton = CancelButton = CloseButton;

            Shown += (s, e) => CloseButton.Focus();
        }

        protected override void OnLoad(EventArgs e)
        {
            // rows can only be measured once the grids exist; sized before the base centres the window
            foreach (var grid in _grids)
            {
                grid.AutoResizeRows(DataGridViewAutoSizeRowsMode.AllCells);
                grid.Height = grid.ColumnHeadersHeight + grid.Rows.Cast<DataGridViewRow>().Sum(r => r.Height) + 2;
            }
            var size = _body.GetPreferredSize(Size.Empty);
            int frame = Height - ClientSize.Height;
            int most = Screen.FromControl(Owner ?? this).WorkingArea.Height - frame, wanted = size.Height + 26 + _buttons.Height;
            ClientSize = new Size(Math.Max(_width, size.Width) + 40 + (wanted > most ? SystemInformation.VerticalScrollBarWidth : 0), Math.Min(most, wanted));
            _scroll.PerformLayout();
            base.OnLoad(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.C) && CopyButton != null) { CopyButton.PerformClick(); return true; }
            // a grid would take Enter to move down a row
            if (keyData == Keys.Enter && ActiveControl is DataGridView) { CloseButton.PerformClick(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>Line items with their words wrapped, so that a long dose is read whole.</summary>
        private DataGridView Grid(DetailSheet.Part part, int[] widths, int width)
        {
            var grid = new DataGridView
            {
                Width = width, Margin = new Padding(0, 0, 0, 4), ReadOnly = true, TabStop = false, RowHeadersVisible = false,
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, AllowUserToResizeColumns = false,
                BackgroundColor = Theme.Card, BorderStyle = BorderStyle.None, GridColor = Theme.Line, ScrollBars = ScrollBars.None,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                EnableHeadersVisualStyles = false, ColumnHeadersHeight = 28, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ClipboardCopyMode = _sheet.Confidential ? DataGridViewClipboardCopyMode.Disable : DataGridViewClipboardCopyMode.EnableWithoutHeaderText
            };
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            { BackColor = Theme.Page, ForeColor = Theme.Muted, SelectionBackColor = Theme.Page, Font = Theme.Small, Padding = new Padding(4, 0, 4, 0) };
            grid.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Theme.Card, ForeColor = Theme.Ink, SelectionBackColor = Theme.Card, SelectionForeColor = Theme.Ink,
                Font = Theme.Body, WrapMode = DataGridViewTriState.True, Padding = new Padding(4, 5, 4, 5)
            };

            // figures keep their width; the longest words give way first and wrap
            var right = part.Columns.Select(c => c.EndsWith(":r")).ToArray();
            int room = width - widths.Where((w, i) => right[i]).Sum(), cap = widths.Where((w, i) => !right[i]).DefaultIfEmpty(0).Max();
            while (cap > 60 && widths.Where((w, i) => !right[i]).Sum(w => Math.Min(w, cap)) > room) cap--;
            var fitted = widths.Select((w, i) => right[i] ? w : Math.Min(w, cap)).ToArray();
            fitted[0] += Math.Max(0, width - fitted.Sum());

            for (int i = 0; i < part.Columns.Length; i++)
            {
                var align = right[i] ? DataGridViewContentAlignment.TopRight : DataGridViewContentAlignment.TopLeft;
                var column = new DataGridViewTextBoxColumn
                { HeaderText = DetailSheet.Name(part.Columns[i]).ToUpperInvariant(), Width = fitted[i], SortMode = DataGridViewColumnSortMode.NotSortable };
                column.DefaultCellStyle.Alignment = align;
                column.HeaderCell.Style.Alignment = right[i] ? DataGridViewContentAlignment.MiddleRight : DataGridViewContentAlignment.MiddleLeft;
                grid.Columns.Add(column);
            }
            foreach (var cells in part.Rows) grid.Rows.Add(cells.Cast<object>().ToArray());
            grid.SelectionChanged += (s, e) => { if (grid.SelectedCells.Count > 0 && _sheet.Confidential) grid.ClearSelection(); };
            return grid;
        }
    }
}
