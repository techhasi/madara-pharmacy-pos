using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>
    /// One priced line of the supplier's invoice: price, discount and printed retail once, and each batch under it with
    /// its own expiry.
    /// </summary>
    public class GrnLineForm : Form
    {
        /// <summary>Shows the form; tests fill it in instead.</summary>
        internal static Action<GrnLineForm> Open = form => form.ShowDialog();

        private class BatchEntry { public string Batch, Expiry; public int? Ordered; public int Received, Free, Loose, LooseFree; }

        private static readonly string[] BatchBoxes = { "batch", "expiry", "ordered", "received", "free", "loose", "loosefree" };

        private readonly ItemDto _item;
        private readonly bool _packs;
        private readonly Dictionary<string, TextBox> _boxes = new Dictionary<string, TextBox>();
        private readonly List<BatchEntry> _batches = new List<BatchEntry>();
        private readonly Label _expiryWords, _priceWarning, _added;
        private bool _sellTyped, _offering;

        /// <summary>What the printed retail price is for: index 0 per pack, 1 per unit.</summary>
        internal readonly ComboBox RetailBasis;

        /// <summary>One request for each batch; empty until the line is accepted.</summary>
        internal readonly List<GrnLineRequest> Result = new List<GrnLineRequest>();
        internal TextBox Box(string name) => _boxes[name];
        internal string Warning => _priceWarning.Text;
        internal string ExpiryWords => _expiryWords.Text;

        public GrnLineForm(ItemDto item, bool packs, SupplierItem known, string supplierCode)
        {
            _item = item;
            _packs = packs;
            Text = item.Name;
            Font = Theme.Body;
            BackColor = Theme.Card;
            ForeColor = Theme.Ink;
            ClientSize = new Size(720, 520);
            Icon = Brand.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowInTaskbar = false;

            var body = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14, 6, 6, 6) };
            Control Input(string name, string caption, int width, string value = "")
            {
                var box = new TextBox { Text = value ?? "", Font = Theme.Input };
                _boxes[name] = box;
                return Make.Field(caption, box, width);
            }
            Label Note(Color colour) => new Label { AutoSize = true, MaximumSize = new Size(660, 0), ForeColor = colour, Margin = new Padding(8, 2, 4, 4) };
            void Row(params Control[] controls)
            {
                var row = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(690, 0), MinimumSize = new Size(690, 0) };
                row.Controls.AddRange(controls);
                body.Controls.Add(row);
            }
            string Price(long cents) => cents > 0 ? Money.Format(cents) : "";
            string count = packs ? " packs" : " qty";
            Label current;

            Row(Input("code", "Supplier's code", 150, known?.SupplierCode ?? supplierCode), Input("sname", "Supplier's name for it", 330, known?.SupplierName),
                Input("pack", "Units per pack", 130, Math.Max(1, item.PackSize).ToString(CultureInfo.InvariantCulture)));
            Row(Input("batch", "Batch no (from the pack)", 200), Input("expiry", "Expiry (MM/YY or dd/mm/yyyy)", 210), _expiryWords = Note(Theme.Muted));
            var quantities = new List<Control> { Input("ordered", "Ordered" + count, 120), Input("received", "Received" + count, 130), Input("free", packs ? "Bonus packs" : "Bonus units", 110) };
            if (packs) quantities.AddRange(new[] { Input("loose", "Loose units", 110), Input("loosefree", "Bonus units", 110) });
            Row(quantities.ToArray());
            Row(Make.Button("Add another batch of this line", AddBatch), Make.Button("Remove last batch", RemoveBatch), _added = Note(Theme.Ink));
            Row(Input("cost", packs ? "Cost of one pack (Rs)" : "Unit cost (Rs)", 170), Input("discount", "Discount %", 100),
                Input("mrp", "Retail / MRP (Rs)", 160), Make.Field("Printed price is", RetailBasis = Make.Combo(110), 130));
            Row(Input("sell", "Selling price per unit (Rs)", 200, Price(item.SellingPriceCents)),
                Input("wholesale", "Wholesale price (Rs)", 170, Price(item.WholesalePriceCents)), current = Note(Theme.Muted));
            current.Text = $"Now: selling Rs {Money.Format(item.SellingPriceCents)}, wholesale Rs {Money.Format(item.WholesalePriceCents)}";
            current.Margin = new Padding(8, 24, 4, 4);
            Row(_priceWarning = Note(Theme.Danger));

            var ok = Theme.KeyHint(Make.Button("Add line", () => Accept(), Theme.Accent), "Enter");
            var cancel = Theme.KeyHint(Make.Button("Cancel", Close), "Esc");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 4, 12, 4) };
            bar.Controls.Add(cancel);
            bar.Controls.Add(ok);
            Controls.Add(body);
            Controls.Add(bar);
            AcceptButton = (IButtonControl)ok;
            CancelButton = (IButtonControl)cancel;
            ActiveControl = _boxes["batch"];

            _boxes["expiry"].TextChanged += (s, e) => _expiryWords.Text =
                Expiry.TryParse(_boxes["expiry"].Text, out var d) ? "= " + d.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) : "";
            _boxes["sell"].TextChanged += (s, e) => { if (!_offering) _sellTyped = true; Warn(); };
            RetailBasis.Items.AddRange(new object[] { "per pack", "per unit" });
            RetailBasis.SelectedIndex = item.MrpPerUnit ? 1 : 0;
            RetailBasis.SelectedIndexChanged += (s, e) => Offer();
            _boxes["mrp"].TextChanged += (s, e) => Offer();
            _boxes["pack"].TextChanged += (s, e) => Offer();
            foreach (var name in new[] { "wholesale", "cost", "discount" }) _boxes[name].TextChanged += (s, e) => Warn();
            Warn();
        }

        private string Value(string name) => _boxes.TryGetValue(name, out var box) ? box.Text.Trim() : "";

        private bool PerUnit => RetailBasis.SelectedIndex == 1;

        /// <summary>Retail of one unit from the printed price; see <see cref="GrnMath.RetailUnit"/>.</summary>
        private long? RetailUnit()
        {
            if (!Money.TryParse(Value("mrp"), out long mrp) || mrp <= 0) return null;
            if (PerUnit) return mrp;
            return int.TryParse(Value("pack"), out int size) && size > 0 ? GrnMath.RetailUnit(mrp, size, false) : (long?)null;
        }

        private void Offer()
        {
            if (!_sellTyped)
            {
                long price = RetailUnit() ?? _item.SellingPriceCents;
                _offering = true;
                _boxes["sell"].Text = price > 0 ? Money.Format(price) : "";
                _offering = false;
            }
            Warn();
        }

        private void Warn()
        {
            var retail = RetailUnit();
            var parts = new List<string>();
            if (retail != null && _item.SellingPriceCents > 0 && _item.SellingPriceCents != retail)
                parts.Add($"Our selling price is Rs {Money.Format(_item.SellingPriceCents)}; the printed retail gives Rs {Money.Format(retail.Value)} a unit.");
            if (retail != null && Money.TryParse(Value("sell"), out long sell) && sell > retail)
                parts.Add("The selling price is above the printed retail.");
            WarnWholesale(parts);
            _priceWarning.Text = string.Join(" ", parts);
        }

        /// <summary>The wholesale price is saved with the selling price, so an old one must not slip through unseen.</summary>
        private void WarnWholesale(List<string> parts)
        {
            // left blank, the selling price is used
            if (!Money.TryParse(Value("sell"), out long sell) || sell == 0 ||
                !Money.TryParse(Value("wholesale") == "" ? Value("sell") : Value("wholesale"), out long wholesale)) return;
            long old = _item.WholesalePriceCents;
            string price = "Wholesale Rs " + Money.Format(wholesale);
            if (old > 0 && wholesale != old) parts.Add($"{price} differs from the current Rs {Money.Format(old)}.");
            else if (old > 0 && sell != _item.SellingPriceCents) parts.Add($"Wholesale is still the old Rs {Money.Format(old)}.");
            var cost = UnitCost();
            if (cost != null && wholesale < cost) parts.Add($"{price} is below the unit cost Rs {Money.Format(cost.Value)}.");
        }

        private long? UnitCost()
        {
            long bps = 0;
            if (!Money.TryParse(Value("cost"), out long cost) || cost > 1_000_000_000 ||
                (Value("discount") != "" && (!Money.TryParse(Value("discount"), out bps) || bps > 10000))) return null;
            if (!int.TryParse(Value("pack"), out int size) || size < 1 || size > 1_000_000) return null;
            var line = _packs ? new GrnLineRequest { Packs = 1, PackSize = size, PackCostCents = cost, DiscountBps = (int)bps }
                              : new GrnLineRequest { ReceivedQty = 1000, UnitCostCents = cost, DiscountBps = (int)bps };
            return GrnMath.Lines(new[] { line })[0].UnitCost;
        }

        /// <summary>The batch now typed in, or null with the reason shown.</summary>
        private BatchEntry ReadBatch()
        {
            bool Count(string name, out int n)
            {
                n = 0;
                return Value(name) == "" || (int.TryParse(Value(name), NumberStyles.None, CultureInfo.InvariantCulture, out n) && n <= 1_000_000);
            }
            if (Value("batch") == "" || !Expiry.TryParse(Value("expiry"), out var expiry) ||
                !Count("received", out int received) || !Count("free", out int free) || !Count("loose", out int loose) ||
                !Count("loosefree", out int looseFree) || !Count("ordered", out int ordered) || (long)received + free + loose + looseFree == 0)
            {
                Ui.Error("Check the batch (type it from the pack), the expiry (MM/YY, MM/YYYY or dd/mm/yyyy) and the quantities.");
                return null;
            }
            if (expiry < DateTime.Today && !Ui.ConfirmDestructive("This batch has already expired. Record it anyway?")) return null;
            return new BatchEntry
            {
                Batch = Value("batch"), Expiry = expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Ordered = Value("ordered") == "" ? (int?)null : ordered, Received = received, Free = free, Loose = loose, LooseFree = looseFree
            };
        }

        private void ShowBatches()
            => _added.Text = _batches.Count == 0 ? "" : "Batches so far: " + string.Join("; ", _batches.Select(b => $"{b.Batch} to {b.Expiry}, {b.Received + b.Loose} + {b.Free + b.LooseFree} bonus"));

        /// <summary>Takes back the batch added last, before the line is added.</summary>
        internal void RemoveBatch()
        {
            if (_batches.Count == 0) return;
            _batches.RemoveAt(_batches.Count - 1);
            ShowBatches();
        }

        internal void AddBatch()
        {
            var batch = ReadBatch();
            if (batch == null) return;
            _batches.Add(batch);
            ShowBatches();
            foreach (var name in BatchBoxes) if (_boxes.TryGetValue(name, out var box)) box.Text = "";
            _boxes["batch"].Focus();
        }

        internal void Accept()
        {
            if (!int.TryParse(Value("pack"), out int size) || size < 1 || size > 1_000_000) { Ui.Error("Units per pack must be 1 or more."); return; }
            long bps = 0, mrp = 0;
            // a line of bonus goods only has no price on the paper
            bool nothingPaid = _batches.All(b => b.Received + b.Loose == 0) && Value("received").Trim('0') == "" && Value("loose").Trim('0') == "";
            long cost = 0;
            if ((!(nothingPaid && Value("cost") == "") && !Money.TryParse(Value("cost"), out cost)) || (Value("discount") != "" && (!Money.TryParse(Value("discount"), out bps) || bps > 10000)) ||
                (Value("mrp") != "" && !Money.TryParse(Value("mrp"), out mrp)))
            {
                Ui.Error("Check the cost, the discount (0 to 100) and the retail price.");
                return;
            }
            if (!Money.TryParse(Value("sell"), out long sell) || sell == 0 ||
                !Money.TryParse(Value("wholesale") == "" ? Value("sell") : Value("wholesale"), out long wholesale))
            {
                Ui.Error("Check the selling and wholesale prices.");
                return;
            }

            var all = _batches.ToList();
            // the boxes are left empty after "Add another batch"
            if (all.Count == 0 || BatchBoxes.Any(n => Value(n) != ""))
            {
                var last = ReadBatch();
                if (last == null) return;
                all.Add(last);
            }
            int each = _packs ? size : 1;
            if (all.Any(b => (long)b.Received * each + b.Loose > 1_000_000 || (long)b.Free * each + b.LooseFree > 1_000_000 ||
                             (long)(b.Ordered ?? 0) * each > int.MaxValue)) { Ui.Error("That quantity is too large."); return; }

            Result.AddRange(all.Select(b => new GrnLineRequest
            {
                ItemId = _item.Id, BatchNo = b.Batch, ExpiryDate = b.Expiry, OrderedQty = b.Ordered * each ?? b.Received * each + b.Loose, PackSize = size,
                ReceivedQty = _packs ? 0 : b.Received, FreeQty = _packs ? b.LooseFree : b.Free, UnitCostCents = _packs ? 0 : cost,
                Packs = _packs ? b.Received : (int?)null, FreePacks = _packs ? b.Free : (int?)null, LooseQty = _packs ? b.Loose : (int?)null,
                PackCostCents = _packs ? cost : (long?)null, DiscountBps = (int)bps, RetailPriceCents = Value("mrp") == "" ? (long?)null : mrp,
                RetailPerUnit = PerUnit,
                SellingPriceCents = sell, WholesalePriceCents = wholesale,
                SupplierCode = Value("code") == "" ? null : Value("code"), SupplierName = Value("sname") == "" ? null : Value("sname")
            }));
            Close();
        }
    }

    /// <summary>Shown after goods received: the number staff write on the supplier's invoice.</summary>
    public class GrnSavedForm : Form
    {
        /// <summary>Shows the form; tests look at it instead.</summary>
        internal static Action<GrnSavedForm> Open = form => form.ShowDialog();

        internal readonly Label Heading, Details;
        internal readonly Action PrintSlip;

        public GrnSavedForm(int grn, string details, Action print)
        {
            PrintSlip = print;
            Text = "Madara POS";
            Font = Theme.Body;
            BackColor = Theme.Card;
            ForeColor = Theme.Ink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var table = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(24) };
            Heading = new Label { Text = $"Write GRN {grn} on the invoice", AutoSize = true, Font = Theme.Px("Segoe UI", 24f, FontStyle.Bold), Margin = new Padding(3, 3, 3, 12) };
            Details = new Label { Text = details, AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(6, 3, 3, 16) };
            var close = Theme.KeyHint(Make.Button("Close", Close, Theme.Accent), "Esc");
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right };
            buttons.Controls.Add(close);
            buttons.Controls.Add(Make.Button("Print GRN number", print));
            table.Controls.Add(Heading);
            table.Controls.Add(Details);
            table.Controls.Add(buttons);
            Controls.Add(table);
            AcceptButton = (IButtonControl)close;
            CancelButton = (IButtonControl)close;
        }
    }
}
