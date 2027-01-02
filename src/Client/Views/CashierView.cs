using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client.Payments;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Scan a slip, discount, take payment, save the bill (US-04), and run the shift (US-08).</summary>
    public class CashierView : View
    {
        public override string Title => "Cashier";
        public override string MenuText => "Cashier menu";

        private static readonly string[] OtherMethods = { "card", "lankaQR", "transfer", "wallet", "voucher", "cheque", "credit" };

        internal readonly TextBox SlipNo, DiscountValue, DiscountReason, Cash, Other, CardLast4, Reference;
        internal readonly ComboBox DiscountType, Method, CardCompany;
        internal readonly ListView Lines, Waiting;
        internal readonly Label Totals, Change, Shift;
        internal SlipResponse Slip;
        internal readonly CustomerPicker Customer;
        internal readonly Button Terminal;
        /// <summary>A device payment that went through and is not yet on a saved bill.</summary>
        private (int Slip, string Method, long Cents, TerminalResult Result)? _approved;
        /// <summary>The device did not answer: this bill's payment is entered by hand.</summary>
        private bool _byHand;
        internal int? ShiftId;

        private readonly MethodTile _cashTile;
        private readonly List<FlatButton> _methodTiles = new List<FlatButton>();
        private readonly TableLayoutPanel _middle;
        private readonly Control _otherRow;
        /// <summary>A large button for each of the shop's card companies, shown while Card is chosen.</summary>
        private readonly TableLayoutPanel _cards = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), AutoScroll = true };
        private const int CardsAcross = 5, CardRowHeight = 80;
        /// <summary>The non-cash amount the screen filled in; null once there is none.</summary>
        private string _filled;
        private bool Filled => _filled != null && Other.Text == _filled;
        /// <summary>More digits arrived than the last-4 box holds: something was scanned into it.</summary>
        private bool _tooMany;
        private readonly ReceiptPreview _preview = new ReceiptPreview { Dock = DockStyle.Fill };
        /// <summary>True while the Cash tile is chosen.</summary>
        private bool _cash = true;
        /// <summary>The input the keypad types into: the last one that had the focus.</summary>
        private TextBox _padBox;

        public CashierView(Api api) : base(api)
        {
            Padding = new Padding(18, 6, 18, 12);
            SlipNo = Make.Box(130, () => Run(LoadSlip));
            SlipNo.Font = Theme.Input;
            Lines = Make.Grid("Name:150", "Qty:45:r", "Expiry:100", "Batch:70", "Unit:70:r", "Amount:80:r");
            DiscountType = Make.Combo(90);
            DiscountType.Items.AddRange(new object[] { "none", "percent", "rupees" });
            DiscountType.SelectedIndex = 0;
            DiscountValue = Make.Box(70);
            DiscountReason = Make.Box(200);
            Totals = Figure(Theme.Ink);
            Change = Figure(Theme.Good);
            Cash = Make.Box(100, () => Run(Pay));
            Cash.Font = Theme.Heading;
            Cash.ForeColor = Theme.AccentDark;
            Cash.BackColor = Theme.Page;
            Cash.BorderStyle = BorderStyle.None;
            Other = Make.Box(100, () => Run(Pay));
            Method = Make.Combo(90);           // not shown: the payment tiles choose it
            Method.Items.AddRange(OtherMethods);
            Method.SelectedIndex = 0;
            Waiting = Make.Grid("Slip no:88", "Rs:72:r");
            Waiting.ShowItemToolTips = true;
            Theme.KeepColumnsFitted(Waiting);     // the figure in full, the number takes the rest
            CardLast4 = Make.Box(50);
            CardLast4.MaxLength = 4;           // never the full card number
            Reference = Make.Box(110);
            CardCompany = Make.Combo(110);      // nothing selected until the cashier picks one
            Customer = new CustomerPicker(api, a => Run(a), 170);
            Customer.Changed += CustomerChanged;
            Shift = new Label { Text = "Checking shift...", Dock = DockStyle.Bottom, Height = 56, Font = Theme.Small, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft };

            // ── payment: method tiles, figures, discount and keypad ──
            var methods = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, Margin = new Padding(0) };
            for (int i = 0; i < 4; i++) methods.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            for (int i = 0; i < 2; i++) methods.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            _cashTile = new MethodTile("Cash", null, () => Choose(null));
            Theme.KeyHint(_cashTile, "F4");
            methods.Controls.Add(_cashTile);
            foreach (var (name, method, key) in new[] { ("Card", "card", "F6"), ("Pay later", "credit", "F7"), ("Cheque", "cheque", null),
                     ("LankaQR", "lankaQR", null), ("Transfer", "transfer", null), ("Wallet", "wallet", null), ("Voucher", "voucher", null) })
            {
                var tile = new MethodTile(name, method, () => Choose(method));
                if (key != null) Theme.KeyHint(tile, key);
                _methodTiles.Add(tile);
                methods.Controls.Add(tile);
            }

            var cashEdge = new Panel { Dock = DockStyle.Bottom, Height = 2, BackColor = Theme.Line };
            Cash.Enter += (s, e) => { cashEdge.BackColor = Theme.Accent; _cash = true; Mark(); };
            Cash.Leave += (s, e) => cashEdge.BackColor = Theme.Line;
            Cash.Dock = DockStyle.Fill;
            var cashHolder = new Panel();
            cashHolder.Controls.Add(Cash);
            cashHolder.Controls.Add(cashEdge);

            var figures = Columns(31, 31, 38);
            figures.Controls.Add(Summary("Bill amount", Totals), 0, 0);
            figures.Controls.Add(Summary("Cash received", cashHolder), 1, 0);
            figures.Controls.Add(Summary("Change", Change), 2, 0);
            var summary = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(4), Margin = new Padding(3) };
            summary.Controls.Add(figures);

            var discount = Columns(30, 25, 45);
            discount.Controls.Add(Stretch(Make.Field("Discount", DiscountType)), 0, 0);
            discount.Controls.Add(Stretch(Make.Field("Value", DiscountValue)), 1, 0);
            discount.Controls.Add(Stretch(Make.Field("Reason", DiscountReason)), 2, 0);

            var other = Columns(34, 30, 36);
            other.Controls.Add(Stretch(Make.Field("Amount", Other)), 0, 0);
            other.Controls.Add(Stretch(Make.Field("Card last 4", CardLast4)), 1, 0);
            other.Controls.Add(Stretch(Make.Field("Reference", Reference)), 2, 0);
            _otherRow = other;
            Other.Enter += (s, e) => { _cash = false; Mark(); };
            _padBox = Cash;
            foreach (var box in new[] { Cash, Other, CardLast4, Reference, DiscountValue }) box.Enter += (s, e) => _padBox = (TextBox)s;

            // Enter goes on to the next thing to fill in, and saves from the last
            void OnEnter(TextBox box, Action then) => box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; then(); } };
            // from the last 4, Enter saves only once all four are there; F5 still saves without them
            OnEnter(CardLast4, () =>
            {
                if (!_tooMany && CardLast4.TextLength == 4) Run(Pay);
                else
                {
                    if (_tooMany) CardLast4.Clear();
                    Say("Type the card's last 4 digits and press Enter, or press F5 to save without them.");
                }
            });
            CardLast4.TextChanged += (s, e) => _tooMany = false;
            // a slip scanned here is loaded, never saved as a reference
            OnEnter(Reference, () =>
            {
                if (!Regex.IsMatch(Reference.Text.Trim(), @"^SL\d+$", RegexOptions.IgnoreCase)) { Run(Pay); return; }
                SlipNo.Text = Reference.Text.Trim();
                Run(LoadSlip);
            });
            OnEnter(DiscountValue, () => (DiscountReason.Text.Trim() == "" ? DiscountReason : _cash ? Cash : Other).Focus());
            OnEnter(DiscountReason, () => (_cash ? Cash : Other).Focus());

            var pad = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 4, Margin = new Padding(0, 2, 0, 0) };
            foreach (var width in new[] { 17, 17, 17, 17, 32 }) pad.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
            for (int i = 0; i < 4; i++) pad.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
            void Put(string text, int column, int row, Action click, ButtonKind kind = ButtonKind.Key, int span = 1, string name = null)
            {
                var key = Tile(text, kind, click);
                key.Font = kind == ButtonKind.Key ? Theme.Heading : Theme.Strong;
                key.Margin = new Padding(2);
                key.AccessibleName = name ?? text;
                pad.Controls.Add(key, column, row);
                pad.SetColumnSpan(key, span);
            }
            for (int digit = 1; digit <= 9; digit++)
            {
                string text = digit.ToString();
                Put(text, (digit - 1) % 3, (digit - 1) / 3, () => Press(text));
            }
            Put("\u2190", 3, 0, () => Press("back"), name: "Backspace");
            Put("C", 3, 1, () => Press("clear"), name: "Clear amount");
            Put(".", 3, 2, () => Press("."));
            Put("0", 0, 3, () => Press("0"));
            Put("00", 1, 3, () => Press("00"));
            Put("Exact", 2, 3, ExactCash, ButtonKind.Soft, 2);
            int at = 0;
            foreach (int rupees in new[] { 500, 1000, 2000, 5000 }) Put("+ Rs " + rupees, 4, at++, () => AddCash(rupees * 100L), ButtonKind.Soft);

            _middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
            _middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            // the payment tiles and the keypad share what the fixed rows leave
            foreach (var style in new[] { new RowStyle(SizeType.Percent, 52), new RowStyle(SizeType.Absolute, 96), new RowStyle(SizeType.Absolute, 60),
                                          new RowStyle(SizeType.Absolute, 0), new RowStyle(SizeType.Absolute, 0), new RowStyle(SizeType.Percent, 48) })
                _middle.RowStyles.Add(style);
            // four across, or three where the window is too narrow for the words
            methods.SizeChanged += (s, e) => Arrange(methods, methods.Width < 380 ? 3 : 4);
            // the middle column's width, not the card row's: that one is a sliver while the row is hidden
            _middle.SizeChanged += (s, e) =>
            {
                if (_cards.Controls.Count == 0 || CardColumns(_cards.Controls.Count) == _cards.ColumnCount) return;
                ShowCardTiles(CardCompany.Items.Cast<string>().ToList());
            };
            int line = 0;
            foreach (var part in new Control[] { methods, summary, discount, _cards, other, pad }) _middle.Controls.Add(part, 0, line++);

            // ── left: the bill to pay, those waiting, and the shift ──
            var find = Columns(42, 58);
            find.Dock = DockStyle.Top;
            find.Height = 44;
            find.Controls.Add(Stretch(Make.Button("Load slip", () => Run(LoadSlip), Color.SteelBlue)), 0, 0);
            find.Controls.Add(Stretch(Theme.KeyHint(Make.Button("Refresh", () => Run(RefreshWaiting)), "F3")), 1, 0);

            var menu = new ContextMenuStrip { Font = Theme.Body };
            menu.Items.Add("Opening", null, (s, e) => Run(OpenShift));
            menu.Items.Add("Paid in / out", null, (s, e) => Run(CashMovement));
            if (api.Is("owner")) menu.Items.Add("Reverse paid in / out", null, (s, e) => Run(ReverseCashMovement));
            menu.Items.Add("Summary", null, (s, e) => Run(Summary));
            menu.Items.Add("Count cash", null, (s, e) => Run(CountCash));
            menu.Items.Add("Close shift", null, (s, e) => Run(() => CloseShift()));
            Disposed += (s, e) => menu.Dispose();
            Button shiftButton = null;
            shiftButton = Make.Button("Shift actions  \u25BC", () => menu.Show(shiftButton, new Point(0, shiftButton.Height)));
            shiftButton.Dock = DockStyle.Bottom;
            shiftButton.AutoSize = false;
            shiftButton.Height = 38;
            var back = Columns(50, 50);
            back.Dock = DockStyle.Bottom;
            back.Height = 42;
            back.Controls.Add(Stretch(Make.Button("Return", () => Go("Returns"))), 0, 0);
            back.Controls.Add(Stretch(Make.Button("Reprint", () => Go("Bills"))), 1, 0);

            var bills = Theme.KeyHint(Make.Button("Supplier bills", () => Run(PaySupplierBill)), "F9");
            bills.Dock = DockStyle.Bottom;
            bills.AutoSize = false;
            bills.Height = 38;
            bills.Visible = api.Is("cashier", "owner");
            var lookup = Columns(api.Is("owner") ? new[] { 50, 50 } : new[] { 100 });
            lookup.Dock = DockStyle.Bottom;
            lookup.Height = 42;
            lookup.Controls.Add(Stretch(Make.Button("Bill inquiry", () => Run(() => BillActions.Inquiry(Api)))), 0, 0);
            if (api.Is("owner")) lookup.Controls.Add(Stretch(Make.Button("Cancel bill", () => Run(CancelBill), Color.Firebrick)), 1, 0);

            var left = new CardPanel { Dock = DockStyle.Left, Width = 208 };
            var no = Make.Field("Bill no  F2", SlipNo);
            no.Dock = DockStyle.Top;
            left.Controls.Add(Waiting);
            left.Controls.Add(find);
            left.Controls.Add(no);
            left.Controls.Add(Shift);
            left.Controls.Add(shiftButton);
            left.Controls.Add(bills);
            left.Controls.Add(lookup);
            left.Controls.Add(back);

            // ── right: the receipt as it will print, and Save ──
            var right = new CardPanel { Dock = DockStyle.Right, Width = 240, Padding = new Padding(12, 8, 12, 10) };
            var heading = new Panel { Dock = DockStyle.Top, Height = 28 };
            var swap = new LinkLabel { Text = "Batch / expiry", Dock = DockStyle.Right, AutoSize = true, LinkColor = Theme.AccentDark, LinkBehavior = LinkBehavior.HoverUnderline, Padding = new Padding(0, 4, 0, 0) };
            heading.Controls.Add(new Label { Text = "Receipt", Dock = DockStyle.Left, AutoSize = true, Font = Theme.Strong, Padding = new Padding(0, 4, 0, 0) });
            heading.Controls.Add(swap);
            bool table = false;
            Lines.Visible = false;
            swap.LinkClicked += (s, e) =>
            {
                table = !table;
                Lines.Visible = table;
                _preview.Visible = !table;
                swap.Text = table ? "Receipt view" : "Batch / expiry";
            };
            var save = Theme.KeyHint(Make.Button("Save bill", () => Run(Pay), Color.DarkGreen), "F5");
            save.AutoSize = false;
            save.Dock = DockStyle.Bottom;
            save.Height = 46;
            var clear = Theme.KeyHint(Make.Button("Clear", Clear), "Esc");
            clear.AutoSize = false;
            clear.Dock = DockStyle.Bottom;
            clear.Height = 36;
            right.Controls.Add(_preview);
            right.Controls.Add(Lines);
            // above the receipt, which has height to spare; the waiting list on the left has none
            Customer.Info.Dock = Customer.Panel.Dock = DockStyle.Top;
            right.Controls.Add(Customer.Info);
            right.Controls.Add(Customer.Panel);
            right.Controls.Add(heading);
            Terminal = Theme.KeyHint(Make.Button("Send to terminal", () => Run(SendToTerminal), Color.SteelBlue), "F8");
            Terminal.AutoSize = false;
            Terminal.Dock = DockStyle.Bottom;
            Terminal.Height = 36;
            Terminal.Visible = false;
            right.Controls.Add(Terminal);
            right.Controls.Add(save);
            right.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 6 });
            if (api.Is("preparer", "cashier", "owner"))
            {
                var under = Columns(50, 50);
                under.Dock = DockStyle.Bottom;
                under.Height = 36;
                var cancelSlip = Theme.KeyHint(Make.Button("Cancel slip", () => Run(CancelSlip), Color.Firebrick), "Del");
                under.Controls.Add(Stretch(cancelSlip), 0, 0);
                under.Controls.Add(Stretch(clear), 1, 0);
                right.Controls.Add(under);
            }
            else right.Controls.Add(clear);

            Controls.Add(_middle);
            Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
            Controls.Add(right);
            Controls.Add(new Panel { Dock = DockStyle.Left, Width = 8 });
            Controls.Add(left);
            SizeChanged += (s, e) => right.Width = Math.Max(236, Math.Min(340, Width * 3 / 10));

            Waiting.SelectedIndexChanged += (s, e) =>
            {
                var picked = Waiting.Selected<string>();
                if (Theme.Sorting(Waiting) || picked == null || picked == Slip?.SlipNo) return;
                SlipNo.Text = picked;
                Run(LoadSlip);
            };
            // a filled-in amount follows a discount given after it
            DiscountValue.TextChanged += (s, e) => { if (Filled) FillDue(); };
            DiscountType.SelectedIndexChanged += (s, e) => { if (Filled) FillDue(); };
            Cash.Enter += (s, e) => DropFilled();
            foreach (var box in new[] { DiscountValue, Cash, Other }) box.TextChanged += (s, e) => Recalculate();
            DiscountType.SelectedIndexChanged += (s, e) => Recalculate();
            Method.SelectedIndexChanged += (s, e) => { Mark(); Recalculate(); };
            CardCompany.SelectedIndexChanged += (s, e) => { Mark(); Recalculate(); };
            Mark();
            Recalculate();
        }

        private static Label Figure(Color colour)
        {
            var label = new Label { Dock = DockStyle.Fill, ForeColor = colour, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            Theme.Fit(label, Theme.Figure, Theme.Heading, Theme.Px("Segoe UI Semibold", 12f), Theme.Strong, Theme.Px("Segoe UI Semibold", 8.5f));
            // a new font puts the label back to its default size; during a window resize the box does not lay it out again
            label.FontChanged += (s, e) =>
            {
                if (label.IsHandleCreated) label.BeginInvoke((Action)(() => label.Parent?.PerformLayout()));
            };
            return label;
        }

        /// <summary>A caption with a large figure in a grey box.</summary>
        private static CardPanel Summary(string caption, Control figure)
        {
            var box = new CardPanel { Dock = DockStyle.Fill, Margin = new Padding(2), Padding = new Padding(6, 4, 2, 4), Tint = Theme.Page };
            figure.Dock = DockStyle.Fill;
            box.Controls.Add(figure);
            box.Controls.Add(new Label { Text = caption, Dock = DockStyle.Top, Height = 18, Font = Theme.Small, ForeColor = Theme.Muted, AutoEllipsis = true });
            return box;
        }

        private static TableLayoutPanel Columns(params int[] percents)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = percents.Length, RowCount = 1, Margin = new Padding(0) };
            foreach (int percent in percents) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, percent));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return row;
        }

        private static Control Stretch(Control control)
        {
            if (control is Button button) button.AutoSize = false;
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(3, 2, 3, 2);
            return control;
        }

        private static void Arrange(TableLayoutPanel grid, int across)
        {
            if (grid.ColumnCount == across) return;
            var tiles = grid.Controls.Cast<Control>().ToList();
            int down = (tiles.Count + across - 1) / across;
            grid.SuspendLayout();
            grid.Controls.Clear();
            grid.ColumnStyles.Clear();
            grid.RowStyles.Clear();
            grid.ColumnCount = across;
            grid.RowCount = down;
            for (int i = 0; i < across; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / across));
            for (int i = 0; i < down; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / down));
            for (int i = 0; i < tiles.Count; i++) grid.Controls.Add(tiles[i], i % across, i / across);
            grid.ResumeLayout();
        }

        /// <summary>The bill's customer changed: points can be spent only by a customer who has some.</summary>
        private void CustomerChanged()
        {
            var c = Customer.Chosen;
            bool points = c != null && c.Points > 0 && c.PointValueCents > 0 && Slip?.Wholesale != true;
            if (points && !DiscountType.Items.Contains("points")) DiscountType.Items.Add("points");
            else if (!points && DiscountType.Items.Contains("points"))
            {
                if (DiscountType.SelectedIndex == 3) { DiscountType.SelectedIndex = 0; DiscountValue.Clear(); }
                DiscountType.Items.Remove("points");
            }
            Recalculate();
        }

        /// <summary>Cash (null) or one of the other methods, as if its tile was pressed.</summary>
        private void Choose(string method)
        {
            _cash = method == null;
            if (_cash) DropFilled();
            else Method.SelectedItem = method;
            Mark();
            _padBox = _cash ? Cash : Other;
            // a non-cash payment is normally for what is still due
            if (!_cash && (Filled || Other.Text.Trim() == "")) FillDue();
            // card: the company comes first, so its buttons take the keyboard
            if (method == "card" && CardCompany.SelectedIndex < 0 && _cards.Controls.Count > 0) _cards.Controls[0].Focus();
            else _padBox.Focus();
        }

        private void FillDue()
        {
            if (Slip == null || _approved != null || !TryDiscount(out _, out _, out long off)) return;
            Money.TryParse(Cash.Text, out long paid);
            long due = Gross - off - paid;
            _filled = due > 0 ? Money.Format(due).Replace(",", "") : "";
            Other.Text = _filled;
            Other.SelectAll();          // typing replaces it
        }

        /// <summary>Back on cash, an amount the screen filled in is taken away, so it cannot be saved by mistake.</summary>
        private void DropFilled()
        {
            if (_approved != null) return;          // money taken on the terminal stays on the bill
            if (Filled) Other.Clear();
            _filled = null;
        }

        private void Mark()
        {
            _cashTile.Current = _cash;
            foreach (var tile in _methodTiles) tile.Current = !_cash && (string)tile.Tag == (string)Method.SelectedItem;
            foreach (FlatButton tile in _cards.Controls) tile.Current = tile.Text == (string)CardCompany.SelectedItem;
            bool show = !_cash || Other.Text.Trim() != "";
            bool cards = show && (string)Method.SelectedItem == "card";
            // hiding the box being typed in would pass the focus along and could pick a non-cash method again
            if (!show && (_otherRow.ContainsFocus || _cards.ContainsFocus)) Cash.Focus();
            _otherRow.Visible = show;
            _cards.Visible = cards;
            _middle.RowStyles[3].Height = cards ? CardRowHeight * Math.Max(1, Math.Min(2, _cards.RowCount)) : 0;
            _middle.RowStyles[4].Height = show ? 60 : 0;
            ShowTerminal();
        }

        private void ShowCardTiles(List<string> names)
        {
            _cards.SuspendLayout();
            var old = _cards.Controls.Cast<Control>().ToList();
            _cards.Controls.Clear();
            old.ForEach(c => c.Dispose());
            _cards.ColumnStyles.Clear();
            _cards.RowStyles.Clear();
            int across = CardColumns(names.Count);
            _cards.ColumnCount = across;
            _cards.RowCount = Math.Max(1, (names.Count + across - 1) / across);
            for (int i = 0; i < across; i++) _cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / across));
            for (int i = 0; i < _cards.RowCount; i++) _cards.RowStyles.Add(new RowStyle(SizeType.Absolute, CardRowHeight));
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                var tile = new CardTile(name, () => PickCard(name));
                if (i < 9) Theme.KeyHint(tile, "Alt+" + (i + 1));
                _cards.Controls.Add(tile, i % across, i / across);
            }
            _cards.ResumeLayout();
            Mark();
        }

        private int CardColumns(int count) => Math.Max(1, Math.Min(Math.Min(CardsAcross, count), _middle.Width > 0 ? _middle.Width / 70 : CardsAcross));

        /// <summary>The company is chosen; on to the terminal when there is one, otherwise the last four digits.</summary>
        private void PickCard(string name)
        {
            CardCompany.SelectedItem = name;
            if (Other.Text.Trim() == "") FillDue();
            if (UsesDevice("card")) Terminal.Focus();
            else CardLast4.Focus();
        }

        private Control FocusedControl()
        {
            Control focused = this;
            while (focused is IContainerControl holder && holder.ActiveControl != null) focused = holder.ActiveControl;
            return focused;
        }

        /// <summary>
        /// Alt+1 to Alt+9 pick a card company (a scanner never holds Alt), and the arrows move between the buttons.
        /// </summary>
        private bool CardKey(Keys key)
        {
            if (_cash || (string)Method.SelectedItem != "card" || _cards.Controls.Count == 0) return false;
            var code = key & Keys.KeyCode;
            int number = code >= Keys.D1 && code <= Keys.D9 ? code - Keys.D1 : code >= Keys.NumPad1 && code <= Keys.NumPad9 ? code - Keys.NumPad1 : -1;
            if ((key & Keys.Modifiers) == Keys.Alt && number >= 0 && number < _cards.Controls.Count)
            {
                PickCard(_cards.Controls[number].Text);
                return true;
            }
            var focused = FocusedControl();
            int at = _cards.Controls.IndexOf(focused);
            int step = key == Keys.Left ? -1 : key == Keys.Right ? 1 : key == Keys.Up ? -_cards.ColumnCount : key == Keys.Down ? _cards.ColumnCount : 0;
            if (at < 0 || step == 0 || (key & Keys.Modifiers) != 0) return false;          // Enter presses the button that has the focus
            _cards.Controls[Math.Max(0, Math.Min(_cards.Controls.Count - 1, at + step))].Focus();
            return true;
        }

        /// <summary>One key of the on-screen keypad: a digit, "00", ".", "back" or "clear".</summary>
        internal void Press(string key)
        {
            var box = _padBox;
            // a selected figure is typed over, as on the real keyboard
            string text = box.TextLength > 0 && box.SelectionLength == box.TextLength ? "" : box.Text;
            if (key == "clear") text = "";
            else if (key == "back") text = box.SelectionLength == box.TextLength ? "" : text.Substring(0, text.Length - 1);
            else if (box == CardLast4 || box == Reference)
            {
                // not money: digits as they come (the card's last four take no point)
                if ((box == Reference || key != ".") && text.Length + key.Length <= box.MaxLength) text += key;
            }
            else if (key == ".") { if (!text.Contains(".")) text = (text == "" ? "0" : text) + "."; }
            else
            {
                int dot = text.IndexOf('.');
                string next = text + key;
                if (next.Length <= 10 && (dot < 0 || next.Length - dot - 1 <= 2)) text = next;
            }
            box.Text = text;
            box.Focus();
            box.SelectionStart = box.TextLength;
            box.SelectionLength = 0;
        }

        public override void Activated()
        {
            SlipNo.Focus();
            Run(async () => { await RefreshShift(); await RefreshWaiting(); await LoadCardCompanies(); });
        }

        /// <summary>The shop's list, which the owner keeps in Settings.</summary>
        internal async Task LoadCardCompanies()
        {
            var names = (await Api.Get<CardCompanyList>("card-companies")).Companies;
            if (names.SequenceEqual(CardCompany.Items.Cast<string>())) return;
            var chosen = CardCompany.SelectedItem;
            CardCompany.Items.Clear();
            CardCompany.Items.AddRange(names.Cast<object>().ToArray());
            CardCompany.SelectedItem = chosen;
            ShowCardTiles(names);
        }

        internal async Task CancelBill()
        {
            var v = Ui.Ask("Cancel bill", new[] { Field.Text("no", "Invoice no") });
            if (v == null || v["no"].Trim() == "") return;
            var bill = await BillActions.ByInvoice(Api, v["no"]);
            if (await BillActions.Cancel(Api, bill)) Say($"{bill.BillNo} cancelled.");
        }

        /// <summary>
        /// A scanner types wherever the focus is. A letter arriving on a button (or in the digits-only last 4) is the
        /// start of a slip number, so it goes to the Bill no box and the rest of the scan follows it there.
        /// </summary>
        private bool ScanKey(Keys key)
        {
            if ((key & Keys.Modifiers & ~Keys.Shift) != 0) return false;
            var code = key & Keys.KeyCode;
            bool letter = code >= Keys.A && code <= Keys.Z;
            bool digit = code >= Keys.D0 && code <= Keys.D9 || code >= Keys.NumPad0 && code <= Keys.NumPad9;
            var focused = FocusedControl();
            if (focused == CardLast4)
            {
                if (digit && CardLast4.TextLength == CardLast4.MaxLength && CardLast4.SelectionLength == 0) _tooMany = true;
                if (!letter) return false;
            }
            else if (focused is TextBoxBase || focused is ComboBox) return false;
            if (letter)
            {
                SlipNo.Focus();
                SlipNo.Text = code.ToString();
                SlipNo.SelectionStart = 1;
                return true;
            }
            if (!digit || !(focused is CardTile)) return false;
            Say("Alt and the number picks a card.");
            return true;
        }

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.Delete && Waiting.Focused && Api.Is("preparer", "cashier", "owner")) Run(CancelSlip);
            else if (key == Keys.F5) Run(Pay);
            else if (key == Keys.F2) { SlipNo.Focus(); SlipNo.SelectAll(); }
            else if (key == Keys.F3) Run(RefreshWaiting);
            else if (key == (Keys.Control | Keys.U)) Customer.Focus();
            else if (key == Keys.F4) Choose(null);
            else if (key == Keys.F6) Choose("card");
            else if (key == Keys.F7) Choose("credit");
            else if (key == Keys.F8 && Terminal.Visible) Run(SendToTerminal);
            else if (key == Keys.F9 && Api.Is("cashier", "owner")) Run(PaySupplierBill);
            else if (key == Keys.Escape) Clear();
            else return CardKey(key) || ScanKey(key);
            return true;
        }

        private static FlatButton Tile(string text, ButtonKind kind, Action click)
        {
            var tile = new FlatButton { Text = text, Kind = kind, Dock = DockStyle.Fill, MinimumSize = Size.Empty, Margin = new Padding(3), Padding = new Padding(0) };
            tile.Click += (s, e) => click();
            return tile;
        }

        private void ExactCash()
        {
            Choose(null);           // a cash key: the screen says cash from here on
            Money.TryParse(Other.Text, out long other);
            if (TryDiscount(out _, out _, out long off)) Cash.Text = Money.Format(Math.Max(0, Gross - off - other)).Replace(",", "");
        }

        private void AddCash(long cents)
        {
            Choose(null);
            Money.TryParse(Cash.Text, out long cash);
            Cash.Text = Money.Format(cash + cents).Replace(",", "");
        }

        /// <summary>Slips printed and not yet paid. Picking one loads it for payment.</summary>
        internal async Task RefreshWaiting()
        {
            var list = await Api.Get<JObject>("slips?status=open");
            Waiting.Items.Clear();
            foreach (var s in (JArray)list["slips"])
                Waiting.Add((string)s["slip_no"], (string)s["slip_no"], Money.Format((long)s["total_cents"]))
                       .ToolTipText = $"{s["created_by"]}, {Fmt.Time((string)s["created_at"])}";
            Theme.ApplySort(Waiting);
            Theme.FitColumns(Waiting);
        }

        private static readonly long[] Notes = { 500000, 200000, 100000, 50000, 10000, 5000, 2000, 1000, 500, 200, 100 };       // no 50 or 25 cent line (OQ-86)

        /// <summary>Adds up the drawer note by note, then closes the shift with that figure filled in.</summary>
        internal async Task CountCash()
        {
            if (ShiftId == null) { Ui.Error("No shift open."); return; }
            var v = Ui.Ask("Cashier counted cash - how many of each?",
                Notes.Select(n => Field.Text(n.ToString(), "Rs " + Money.Format(n))).ToArray());
            if (v == null) return;
            long total = 0;
            foreach (long note in Notes)
            {
                string text = v[note.ToString()].Trim();
                if (text == "") continue;
                if (!int.TryParse(text, out int count) || count < 0) { Ui.Error("Counts must be whole numbers."); return; }
                total += note * count;
            }
            await CloseShift(total);
        }

        // ── shift ────────────────────────────────────────────────────────────
        internal async Task RefreshShift()
        {
            var shift = await Api.Get<JObject>("shifts/current");
            ShiftId = (int?)shift["id"];
            Shift.Text = ShiftId == null ? "No shift open"
                : $"Shift open since {Fmt.Time((string)shift["opened_at"])}, float Rs {Money.Format((long)shift["opening_cash_cents"])}";
            Shift.ForeColor = ShiftId == null ? Theme.Danger : Theme.Muted;
        }

        internal async Task OpenShift()
        {
            var v = Ui.AskDestructive("Open shift", new[] { Field.Text("float", "Cash in drawer (Rs)") });
            if (v == null) return;
            if (!Money.TryParse(v["float"], out long cents)) { Ui.Error("Enter the amount, for example 5000 or 5000.50."); return; }
            await Api.Post<JObject>("shifts/open", new OpenShiftRequest { OpeningCashCents = cents });
            await RefreshShift();
        }

        private static readonly (string Code, string Words)[] CashKinds =
            { ("paid_in", "Paid in"), ("paid_out", "Paid out"), ("petty", "Petty cash"), ("expense", "Expense") };

        internal async Task CashMovement()
        {
            if (ShiftId == null) { Ui.Error("Open a shift first."); return; }
            string done = null;
            var made = await SendEntry("cash|" + ShiftId, "Cash in / out", new[]
            {
                Field.Choice("type", "Type", CashKinds.Select(k => k.Words).ToArray()),
                Field.Text("amount", "Amount (Rs)"), Field.Text("reason", "Reason")
            }, (v, last) =>
            {
                string reason = v["reason"].Trim();
                if (!Money.TryParse(v["amount"], out long cents) || cents == 0 || reason == "")
                {
                    Ui.Error("Enter an amount above zero and a reason.");
                    return null;
                }
                done = $"Recorded {v["type"]} Rs {Money.Format(cents)}";
                return new Unanswered
                {
                    What = string.Join("|", v["type"], cents, reason), Path = $"shifts/{ShiftId}/cash-movements",
                    Body = new CashMovementRequest { Type = CashKinds.FirstOrDefault(k => k.Words == v["type"]).Code ?? v["type"], AmountCents = cents, Reason = reason, RequestId = Guid.NewGuid().ToString() }
                };
            });
            if (made != null && !AlreadySaved(made, "cash movement")) Say(done);
        }

        /// <summary>The owner undoes a paid in / out typed by mistake in a shift still open; both entries are kept.</summary>
        internal async Task ReverseCashMovement()
        {
            var open = (await Api.Get<OpenCashMovementList>("cash-movements")).Movements;
            if (open.Count == 0) { Ui.Info("There is no paid in or paid out to reverse in an open shift."); return; }
            var labels = open.Select(m => $"{m.Cashier}  |  {CashKinds.FirstOrDefault(k => k.Code == m.Type).Words}  |  Rs {Money.Format(m.AmountCents)}" +
                                          $"  |  {Fmt.Time(m.At)}  |  {m.Reason}  |  #{m.Id}").ToArray();
            string done = null;
            var made = await SendEntry("cash-reverse", "Reverse paid in / out", new[]
            {
                Field.Choice("movement", "Entry", labels), Field.Text("reason", "Reason (no patient or customer names)")
            }, (v, last) =>
            {
                string reason = v["reason"].Trim();
                int at = Array.IndexOf(labels, v["movement"]);
                if (at < 0 || reason == "") { Ui.Error("Choose the entry and type the reason."); return null; }
                var m = open[at];
                string what = m.Id + "|" + reason;
                if (what != last?.What && !Ui.ConfirmDestructive(
                        $"Reverse Rs {Money.Format(m.AmountCents)}, {m.Reason}?\nBoth entries are kept. The drawer is expected to hold what it held before it.")) return null;
                done = $"Reversed Rs {Money.Format(m.AmountCents)}, {m.Reason}.";
                return new Unanswered
                {
                    What = what, Path = $"cash-movements/{m.Id}/reverse",
                    Body = new CashReverseRequest { Reason = reason, RequestId = Guid.NewGuid().ToString() }
                };
            });
            if (made != null && !AlreadySaved(made, "reversal")) Say(done);
        }

        /// <summary>Bills marked "Pay at cashier" on goods received, paid in cash from this drawer.</summary>
        internal async Task PaySupplierBill()
        {
            // one sent and not answered comes first, even when its bill is off the list or the shift is closed
            var settled = await SettleEntry("supplier-bill", e =>
                $"A payment of Rs {Money.Format(((CashierBillPayRequest)e.Body).AmountCents)} to {((CashierBill)e.Chosen).Supplier}, " +
                $"invoice {((CashierBill)e.Chosen).InvoiceNo}, was not confirmed.\nSend it again? It cannot be recorded twice; " +
                "if it was not saved the first time, it is recorded now.");
            if (settled != null && !AlreadySaved(settled, "payment")) Ui.Info("The payment is now recorded.");
            await RefreshShift();
            if (ShiftId == null) { Ui.Error("Open a shift first. Supplier bills are paid from the cash in your drawer."); return; }
            var waiting = (await Api.Get<CashierBillList>("cashier/supplier-bills")).Bills;
            if (waiting.Count == 0) { Ui.Info("No supplier bill is waiting to be paid at the cashier."); return; }
            var labels = waiting.Select(b => $"{b.Supplier}  |  {b.InvoiceNo}  |  {b.InvoiceDate}  |  Rs {Money.Format(b.DueCents)}  |  GRN {b.GrnId}").ToArray();
            string done = null;
            var made = await SendEntry("supplier-bill", "Supplier bills", new[]
            {
                Field.Choice("bill", "Bill to pay in cash", labels), Field.Text("amount", "Amount (Rs, empty = all that is due)")
            }, (v, last) =>
            {
                int at = Array.IndexOf(labels, v["bill"]);
                if (at < 0) { Ui.Error("Choose the bill."); return null; }
                var bill = waiting[at];
                long cents = bill.DueCents;
                if (v["amount"].Trim() != "" && (!Money.TryParse(v["amount"], out cents) || cents == 0)) { Ui.Error("Enter the amount paid, or leave it empty."); return null; }
                string what = bill.GrnId + "|" + cents;
                if (what != last?.What)
                {
                    if (cents > bill.DueCents) { Ui.Error($"Only Rs {Money.Format(bill.DueCents)} is due on this bill."); return null; }
                    if (!Ui.ConfirmDestructive($"Pay Rs {Money.Format(cents)} in cash from your drawer to {bill.Supplier}, invoice {bill.InvoiceNo}?")) return null;
                }
                done = $"Paid Rs {Money.Format(cents)} to {bill.Supplier}, invoice {bill.InvoiceNo}.";
                return new Unanswered
                {
                    What = what, Path = $"cashier/supplier-bills/{bill.GrnId}/pay", Chosen = bill,
                    Body = new CashierBillPayRequest { AmountCents = cents, DueCents = bill.DueCents, RequestId = Guid.NewGuid().ToString() }
                };
            });
            if (made != null && !AlreadySaved(made, "payment")) Say(done);
        }

        /// <summary>A printed slip nobody will pay: its stock is free again at once instead of when it expires.</summary>
        internal async Task CancelSlip()
        {
            if (_charging) { Say("Waiting for the terminal - finish or cancel it there first."); return; }
            if (Slip == null) { Ui.Error("Choose or load the slip first."); return; }
            var slip = Slip;
            if (!Ui.ConfirmDestructive($"Cancel slip {slip.SlipNo}? Its stock is released and it cannot be paid.")) return;
            await Api.Post<JObject>($"slips/{slip.Id}/cancel", new CancelRequest { Reason = "cancelled at the cashier" });
            Clear();
            await RefreshWaiting();
            Say($"Slip {slip.SlipNo} cancelled.");
        }

        internal async Task Summary()
        {
            if (ShiftId == null) { Ui.Error("No shift open."); return; }
            var s = await Api.Get<JObject>("reports/cashier-summary?shift_id=" + ShiftId);
            Ui.Info($"Bills: {s["bills_count"]}\nNet sales: Rs {Money.Format((long)s["net_cents"])}\n" +
                    $"Cash taken: Rs {Money.Format((long)s["cash_in_cents"])}\nCard: Rs {Money.Format((long)s["card_in_cents"])}" +
                    CardLines(s["cards"].ToObject<List<CardTotal>>()) + $"\nRefunds paid: Rs {Money.Format((long)s["refunds_cents"])}" +
                    $"\nSupplier bills paid: Rs {Money.Format((long)s["supplier_bills_cents"])}");
        }

        private static string CardLines(IEnumerable<CardTotal> cards)
            => string.Concat(cards.Select(c => $"\n    {c.Company}: Rs {Money.Format(c.AmountCents)}"));

        internal async Task CloseShift(long? already = null)
        {
            if (ShiftId == null) { Ui.Error("No shift open."); return; }
            var v = Ui.AskDestructive("Close shift", new[] { Field.Text("counted", "Cash counted (Rs)", already == null ? "" : Money.Format(already.Value).Replace(",", "")), Field.Text("notes", "Notes") });
            if (v == null) return;
            if (!Money.TryParse(v["counted"], out long cents)) { Ui.Error("Enter the counted amount."); return; }
            var r = await Api.Post<ShiftCloseResponse>($"shifts/{ShiftId}/close", new CloseShiftRequest { CountedCashCents = cents, Notes = v["notes"] });
            Printing.Print("Shift close", Printing.ShiftClose(r));
            Ui.Info($"Shift closed.\nExpected: Rs {Money.Format(r.ExpectedCashCents)}\n" +
                    $"Counted: Rs {Money.Format(cents)}\nVariance: Rs {Money.Format(r.VarianceCents)}\n" +
                    $"Card: Rs {Money.Format(r.CardInCents)}" + CardLines(r.Cards));
            await RefreshShift();
        }

        // ── slip and payment ─────────────────────────────────────────────────
        internal async Task LoadSlip()
        {
            string no = SlipNo.Text.Trim();
            if (no.Length == 0 || _charging) return;
            Clear();
            await LoadCardCompanies();
            var list = await Api.Get<JObject>("slips?slip_no=" + Uri.EscapeDataString(no));
            var found = ((JArray)list["slips"]).FirstOrDefault();
            if (found == null) { Ui.Error($"Slip {no} was not found."); return; }
            if ((string)found["status"] != "open") { Ui.Error($"Slip {no} is {found["status"]}. It cannot be paid."); return; }

            Slip = await Api.Get<SlipResponse>("slips/" + found["id"]);
            SlipNo.Text = Slip.SlipNo;
            foreach (var l in Slip.Lines)
            {
                var row = Lines.Add(l, l.Name, l.BatchNo, l.ExpiryDate, l.Qty, Money.Format(l.UnitPriceCents), Money.Format(l.Qty * l.UnitPriceCents));
                row.ForeColor = Fmt.ExpiryColor(l.ExpiryDate);
            }
            Theme.ApplySort(Lines);
            if (Slip.CustomerId != null) Customer.Set(await Api.Get<CustomerDto>("customers/" + Slip.CustomerId));
            Recalculate();
            Cash.Focus();
            Say($"Slip {Slip.SlipNo} loaded.");
        }

        private long Gross => Slip?.Lines.Sum(l => l.Qty * l.UnitPriceCents) ?? 0;

        /// <summary>Discount as the service wants it: basis points for percent, cents for rupees.</summary>
        private bool TryDiscount(out string type, out int value, out long amount)
        {
            type = null; value = 0; amount = 0;
            if (DiscountType.SelectedIndex == 0) return true;
            if (DiscountType.SelectedIndex == 3)
            {
                if (!int.TryParse(DiscountValue.Text.Trim(), out int points)) return DiscountValue.Text.Trim() == "";
                long worth = points * (Customer.Chosen?.PointValueCents ?? 0);
                if (points <= 0 || worth <= 0 || points > Customer.Chosen.Points || worth > Gross) return false;
                type = "loyalty"; value = points; amount = worth;
                return true;
            }
            // two decimals read the same way for percent (to basis points) and rupees (to cents)
            if (!Money.TryParse(DiscountValue.Text, out long parsed)) return DiscountValue.Text.Trim() == "";
            bool percent = DiscountType.SelectedIndex == 1;
            if (percent ? parsed > 10000 : parsed > Gross || parsed > int.MaxValue) return false;
            type = percent ? "percent" : "fixed";
            value = (int)parsed;
            amount = percent ? Gross * value / 10000 : value;
            return true;
        }

        private void Recalculate()
        {
            bool discountOk = TryDiscount(out _, out _, out long discount);
            long net = Gross - discount;
            long saved = Slip == null || !discountOk ? 0 : Saved(discount);
            Totals.Text = discountOk ? "Rs " + Money.Format(net) + (discount > 0 ? $"\nafter {Money.Format(discount)} off {Money.Format(Gross)}" : "")
                                       // the discount is already named above; this adds what is under the printed price
                                       + (saved > discount ? $"\nYou save {Money.Format(saved)}" : "") : "Check the discount";

            Money.TryParse(Cash.Text, out long cash);
            Money.TryParse(Other.Text, out long other);
            long balance = cash + other - net;
            Change.Text = Slip == null ? "" : balance >= 0 ? "Change Rs " + Money.Format(balance) : "Still due Rs " + Money.Format(-balance);
            Change.ForeColor = balance >= 0 ? Theme.Good : Theme.Danger;
            ShowReceipt(discountOk ? discount : 0, cash, other);
            ShowTerminal();
        }

        private long Saved(long discount)
            => GrnMath.Saved(Slip.Lines.Select(l => (l.MrpCents, l.UnitPriceCents, l.Qty)), discount);

        /// <summary>The loaded slip set out like the printed receipt.</summary>
        private void ShowReceipt(long discount, long cash, long other)
        {
            // no logo while the bill is being made up: the lines and total need the room
            var doc = new List<PrintLine> { new PrintLine("Madara Pharmacy", bold: true, center: true) };
            if (Slip == null)
            {
                doc.Add(new PrintLine("Scan a slip or pick one from the waiting list.", center: true) { Colour = Theme.Muted });
                _preview.Show(doc);
                return;
            }
            doc.Add(new PrintLine("Slip " + Slip.SlipNo, center: true));
            if (Slip.Wholesale) doc.Add(new PrintLine("WHOLESALE: " + Slip.BuyerName, bold: true, center: true));
            doc.Add(new PrintLine { Rule = true });
            foreach (var l in Slip.Lines)
            {
                doc.Add(new PrintLine($"{l.Qty} \u00D7 {l.Name}", Money.Format(l.Qty * l.UnitPriceCents)));
                var colour = Fmt.ExpiryColor(l.ExpiryDate);
                if (colour != SystemColors.WindowText) doc.Add(new PrintLine($"  batch {l.BatchNo} expires {l.ExpiryDate}") { Colour = colour });
            }
            doc.Add(new PrintLine { Rule = true });
            doc.Add(new PrintLine("Gross", Money.Format(Gross)));
            if (discount > 0) doc.Add(new PrintLine("Discount", "-" + Money.Format(discount)));
            doc.Add(new PrintLine("NET Rs", Money.Format(Gross - discount), bold: true));
            if (cash > 0) doc.Add(new PrintLine("Paid cash", Money.Format(cash)));
            if (other > 0) doc.Add(new PrintLine("Paid " + Printing.Method(new PaymentRequest
                { Method = (string)Method.SelectedItem, CardCompany = (string)Method.SelectedItem == "card" ? (string)CardCompany.SelectedItem : null }), Money.Format(other)));
            long balance = cash + other - (Gross - discount);
            if (cash + other > 0) doc.Add(new PrintLine(balance >= 0 ? "Change" : "Still due", Money.Format(Math.Abs(balance))));
            doc.Add(new PrintLine(Printing.Pieces(Slip.Lines.Sum(l => l.Qty)), center: true));
            long saved = Saved(discount);
            if (saved > 0) doc.Add(new PrintLine("You saved Rs " + Money.Format(saved), bold: true, center: true));
            _preview.Show(doc);
        }

        internal async Task Pay()
        {
            if (Slip == null) { Ui.Error("Load a slip first."); return; }
            if (!TryDiscount(out var type, out int value, out long discount)) { Ui.Error("Check the discount."); return; }
            if (!Customer.Resolved()) return;

            var payments = new List<PaymentRequest>();
            foreach (var (box, method) in new[] { (Cash, "cash"), (Other, (string)Method.SelectedItem) })
            {
                if (box.Text.Trim() == "") continue;
                if (!Money.TryParse(box.Text, out long cents)) { Ui.Error("Check the payment amount: " + box.Text); return; }
                if (cents == 0) continue;
                var payment = new PaymentRequest { Method = method, AmountCents = cents };
                if (method != "cash")
                {
                    if (CardLast4.Text.Trim() != "") payment.CardLast4 = CardLast4.Text.Trim();
                    if (Reference.Text.Trim() != "") payment.Reference = Reference.Text.Trim();
                }
                if (method == "card")
                {
                    payment.CardCompany = (string)CardCompany.SelectedItem;
                    if (payment.CardCompany == null) { Ui.Error("Choose the card company."); return; }
                }
                payments.Add(payment);
            }
            if (payments.Count == 0) { Ui.Error("Enter the payment."); return; }
            long shortBy = Gross - discount - payments.Sum(p => p.AmountCents);
            if (shortBy > 0) { Ui.Error($"Not enough paid. Rs {Money.Format(shortBy)} is still due."); (_cash ? Cash : Other).Focus(); return; }
            if (payments.Any(p => p.Method == "credit") && Customer.Chosen == null) { Ui.Error("Choose the customer for pay later (Ctrl+U)."); return; }
            await RefreshShift();               // it may have been opened or closed at another counter
            if (ShiftId == null)
            {
                if (!Ui.Warn("No shift is open. Start your shift to save this bill.", "Start shift")) return;
                await OpenShift();
                if (ShiftId == null) return;
            }

            // money already taken on the device must be on this bill, or the customer pays twice
            if (_approved != null && !payments.Any(p => p.Method == _approved.Value.Method && p.AmountCents == _approved.Value.Cents))
            {
                Ui.Error($"Rs {Money.Format(_approved.Value.Cents)} was approved on the terminal. Keep that {_approved.Value.Method} payment, " +
                         "or reverse it on the terminal and press Esc.");
                return;
            }

            // the device is asked only for a payment the bill can take
            var device = payments.FirstOrDefault(p => p.Method == "card" || p.Method == "lankaQR");
            if (device != null && UsesDevice(device.Method))
            {
                long net = Gross - discount;
                if (payments.Sum(p => p.AmountCents) < net || payments.Where(p => p.Method != "cash").Sum(p => p.AmountCents) > net)
                { Ui.Error("Check the payment amounts before using the terminal."); return; }
                var paid = await Charge(device.Method, device.AmountCents);
                if (paid == null) return;
                device.Reference = paid.ApprovalCode ?? device.Reference;
                device.CardLast4 = device.Method == "card" ? paid.CardLast4 ?? device.CardLast4 : device.CardLast4;
                if (device.Method == "card" && CardCompany.Items.Contains(paid.CardCompany ?? "")) device.CardCompany = paid.CardCompany;
            }

            var request = new CreateBillRequest
            {
                CustomerId = Customer.Chosen?.Id ?? 0,
                SlipId = Slip.Id, Type = "retail", DiscountType = type, DiscountValue = value,
                DiscountReason = DiscountReason.Text.Trim(), Payments = payments
            };
            BillResponse bill;
            try { bill = await SaveBill(request); }
            catch (ApiException ex) when (ex.Code == "discount_override_required")
            {
                var v = Ui.Ask(ex.Message, new[] { Field.Text("user", "Owner username"), Field.Password("pin", "Owner PIN") });
                if (v == null) return;
                request.OverrideUsername = v["user"];
                request.OverridePin = v["pin"];
                try { bill = await SaveBill(request); }
                catch (ApiException bad) when (bad.Status == 401)
                {
                    // the service's own words once a lock is near
                    Ui.Error(bad.Message == "bad credentials" ? "The owner username or PIN is wrong." : bad.Message);
                    return;
                }
            }

            _approved = null;
            Clear();
            SlipNo.Clear();
            SlipNo.Focus();
            string order = bill.OrderNo == null ? "" : $"Order no {bill.OrderNo}. ";
            Say($"{order}Invoice no {bill.BillNo} saved. Change Rs {Money.Format(bill.ChangeCents)}");
            await RefreshWaiting();
            try
            {
                var detail = await Api.Get<BillDetail>("bills/" + bill.Id);
                Printing.Print("Receipt " + bill.BillNo, Printing.Receipt(detail));
                detail.Shop = null;             // the screen leaves the address out
                _preview.Show(Printing.Receipt(detail));    // stays up, order number and all, until the next slip
            }
            catch (ApiException ex) { Ui.Error($"Invoice {bill.BillNo} is saved but the receipt could not be loaded: {ex.Message}"); }
            Ui.Info((bill.OrderNo == null ? "" : $"Order no {bill.OrderNo}\n") + $"Invoice no {bill.BillNo} saved.\nChange: Rs {Money.Format(bill.ChangeCents)}");
        }

        /// <summary>
        /// Posts the bill. When money is already taken on the terminal and the post fails (a timeout above all, which does
        /// not say whether it was saved), the slip's bill is looked for before anyone is told to reverse the payment.
        /// </summary>
        private async Task<BillResponse> SaveBill(CreateBillRequest request)
        {
            try { return await Api.Post<BillResponse>("bills", request); }
            catch (ApiException ex) when (_approved != null && ex.Code != "discount_override_required" &&
                                          !(ex.Status == 401 && request.OverridePin != null))
            {
                var paid = _approved.Value;
                string taken = $"The customer has already paid Rs {Money.Format(paid.Cents)} on the terminal";
                BillDetail saved = null;
                try { saved = await Api.Get<BillDetail>("bills?slip_id=" + request.SlipId); }
                catch (ApiException look) when (look.Status == 404) { }
                catch (ApiException)
                {
                    Ui.Error(taken + ", and it could not be checked whether the bill was saved.\n" +
                             "Do not reverse the payment until you have looked for the bill under Bills.");
                    throw ex;
                }
                // the slip may have been paid another way at another counter; then this money is on no bill
                if (saved != null && saved.Payments.Any(p => p.Method == paid.Method && p.AmountCents == paid.Cents)) return saved;
                Ui.Error(taken + ", but the bill is not saved.\n" +
                         "Put it right and press Save again (the terminal is not charged twice), or reverse the payment on the terminal.");
                throw;
            }
        }

        private bool UsesDevice(string method)
            => !_byHand && (method == "card" ? !(PaymentDevices.Card() is ManualTerminal) : method == "lankaQR" && !(PaymentDevices.Qr() is ManualTerminal));

        private void ShowTerminal()
        {
            if (Terminal != null) Terminal.Visible = (!_cash || Other.Text.Trim() != "") && Method.SelectedItem is string method && UsesDevice(method);
        }

        /// <summary>Charges the amount typed, so the approval is on the screen before the bill is saved.</summary>
        internal async Task SendToTerminal()
        {
            string method = (string)Method.SelectedItem;
            if (Slip == null) { Ui.Error("Load a slip first."); return; }
            if (!UsesDevice(method)) return;
            if (!TryDiscount(out _, out _, out long off) || !Money.TryParse(Other.Text, out long cents) || cents <= 0 || cents > Gross - off)
            { Ui.Error("Enter an amount up to what is due."); return; }
            var result = await Charge(method, cents);
            if (result == null) return;
            Reference.Text = result.ApprovalCode ?? "";
            if (method == "card")
            {
                CardLast4.Text = result.CardLast4 ?? "";
                if (CardCompany.Items.Contains(result.CardCompany ?? "")) CardCompany.SelectedItem = result.CardCompany;
            }
            Say($"Rs {Money.Format(cents)} approved. Press F5 to save the bill.");
        }

        /// <summary>The approval, or null when nothing was paid. An approval already held for this bill is used again.</summary>
        private async Task<TerminalResult> Charge(string method, long cents)
        {
            if (_approved is var held && held != null && held.Value.Slip == Slip.Id && held.Value.Method == method && held.Value.Cents == cents)
                return held.Value.Result;
            if (_approved != null)
            {
                Ui.Error($"Rs {Money.Format(_approved.Value.Cents)} was already approved. Keep that amount, or reverse it on the terminal and press Esc.");
                return null;
            }
            var slip = Slip;
            string billRef = slip.SlipNo;
            Say("Waiting for the terminal...");
            _charging = true;       // the slip stays on the screen until the terminal answers
            try { return await Ask(slip.Id, method, cents, billRef); }
            finally { _charging = false; }
        }

        private bool _charging;

        private async Task<TerminalResult> Ask(int slipId, string method, long cents, string billRef)
        {
            TerminalResult result;
            if (method == "card")
                result = await PaymentDevices.Guard(() => PaymentDevices.Card().Charge(cents, billRef));
            else
            {
                var link = PaymentDevices.Qr();
                QrRequest request = null;
                result = await PaymentDevices.Guard(async () => { request = await link.Request(cents, billRef); return new TerminalResult { Status = TerminalStatus.Approved }; });
                if (result.Status == TerminalStatus.Approved)
                {
                    if (!Ui.ConfirmDestructive($"LankaQR Rs {Money.Format(cents)}, reference {request.Reference}\n{request.Payload}\n\nHas the customer paid?")) return null;
                    result = await PaymentDevices.Guard(() => link.Check(request));
                }
            }
            if (result.Status == TerminalStatus.Approved)
            {
                _approved = (slipId, method, cents, result);
                _filled = null;             // no longer the screen's amount to take away or change
                return result;
            }
            if (result.Status == TerminalStatus.Declined)
                Ui.Error("The payment was declined. Nothing was saved.");
            else
            {
                _byHand = true;
                ShowTerminal();
                Ui.Error("The terminal did not answer. Nothing was saved.\nTo take the payment by hand, check it did not go through, use the terminal, " +
                         "enter the approval code here and press Save again.");
            }
            return null;
        }

        private void Clear()
        {
            if (_charging) { Say("Waiting for the terminal - finish or cancel it there first."); return; }
            if (_approved != null)
                Ui.Info($"Rs {Money.Format(_approved.Value.Cents)} was approved on the terminal and no bill was saved. Reverse it on the terminal.");
            _approved = null;
            _byHand = false;
            Slip = null;
            Customer.Set(null);
            Lines.Items.Clear();
            DiscountType.SelectedIndex = 0;
            foreach (var box in new[] { DiscountValue, DiscountReason, Cash, Other, CardLast4, Reference }) box.Clear();
            CardCompany.SelectedIndex = -1;
            _cash = true;
            _padBox = Cash;
            Mark();
            Recalculate();
        }
    }

    /// <summary>Draws receipt lines the way the printer does, to the width of the card, scrolling when long.</summary>
    internal class ReceiptPreview : Panel
    {
        private readonly PictureBox _paper = new PictureBox();
        private List<PrintLine> _doc = new List<PrintLine>();

        public ReceiptPreview()
        {
            AutoScroll = true;
            BackColor = Theme.Card;
            Controls.Add(_paper);
            _paper.Paint += (s, e) => Printing.Draw(e.Graphics, _doc, _paper.Width);
            SizeChanged += (s, e) => Fit();
        }

        public void Show(List<PrintLine> doc)
        {
            _doc = doc;
            Fit();
        }

        private void Fit()
        {
            // room is always left for the scroll bar, so its arrival does not rewrap the text
            int width = Math.Max(100, Width - SystemInformation.VerticalScrollBarWidth - 2);
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
                _paper.Size = new Size(width, (int)Printing.Draw(g, _doc, width) + 6);
            _paper.Invalidate();
        }
    }
}
