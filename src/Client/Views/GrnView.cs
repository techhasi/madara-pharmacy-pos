using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    internal class Supplier
    {
        public int Id;
        public string Name;
        [Newtonsoft.Json.JsonProperty("cheque_payee")] public string ChequePayee;
        public override string ToString() => Name;
    }

    internal class ReceivedLine
    {
        public GrnLineRequest Request;
        public string Name;
    }

    /// <summary>Goods received: stock and prices enter the system here.</summary>
    public class GrnView : View
    {
        public override string Title => "Goods received";
        public override string MenuText => "Purchase / GRN";

        internal readonly ComboBox Suppliers;
        /// <summary>InvoiceValue is the net: what the invoice says is to be paid.</summary>
        internal readonly TextBox InvoiceNo, InvoiceDate, Item, Gross, Discount, InvoiceValue, ExtraDiscount, DueDate;
        internal readonly TextBox Vat, ChequeNo, ChequeDate, Payee;
        internal readonly CheckBox CashBill, PaidNowBox, AtCashierBox;
        internal readonly ComboBox PaidMethod;
        internal readonly Label Totals;
        /// <summary>The chosen supplier's last GRN, what is owed and the credit limit.</summary>
        internal readonly Label Dealer;
        private int _lineNo;
        private int? _lineSupplier;         // whose codes the lines carry
        private bool _loading;
        internal readonly CheckBox InPacks;
        internal readonly ListView Lines;
        internal readonly List<ReceivedLine> Received = new List<ReceivedLine>();
        private int? _pendingGrn;
        // goods received against a purchase order: what is still to come, at the side of the lines
        private PurchaseOrderDto _order;
        private int? _chosenOrder;
        internal readonly ListView Outstanding;
        internal readonly Panel OrderPanel;
        private readonly Label _orderTitle;
        /// <summary>Items of which more has been entered than the order still expected.</summary>
        internal readonly Label OverNote;
        /// <summary>The purchase order the goods being entered answer, if any.</summary>
        internal int? PurchaseOrderId => _order?.Id;

        public GrnView(Api api) : base(api)
        {
            Suppliers = Make.Combo(200);
            InvoiceNo = Make.Box(120);
            InvoiceDate = Make.Box(90);
            InvoiceDate.Text = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Item = Make.Box(180, () => Run(AddLine));
            Gross = Make.Box(100);
            Discount = Make.Box(90);
            InvoiceValue = Make.Box(100);
            ExtraDiscount = Make.Box(90);
            DueDate = Make.Box(90);
            Vat = Make.Box(80);
            CashBill = new CheckBox { Text = "Cash bill", AutoSize = true, Margin = new Padding(8, 12, 4, 4) };
            PaidNowBox = new CheckBox { Text = "Paid now", AutoSize = true, Margin = new Padding(8, 12, 0, 4) };
            AtCashierBox = new CheckBox { Text = "Pay at cashier", AutoSize = true, Margin = new Padding(8, 12, 0, 4) };
            PaidMethod = Make.Combo(90);
            PaidMethod.Items.AddRange(new object[] { "cash", "cheque" });
            PaidMethod.SelectedIndex = 0;
            ChequeNo = Make.Box(100);
            ChequeDate = Make.Box(90);          // left empty the service takes today, so no old date is carried forward
            Payee = Make.Box(140);
            Totals = new Label { Dock = DockStyle.Bottom, Height = 40, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft };
            Dealer = new Label { Dock = DockStyle.Top, Height = 22, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            InPacks = new CheckBox { Text = "Receive in packs", AutoSize = true, Margin = new Padding(8, 12, 4, 4) };
            foreach (var box in new[] { Gross, Discount, Vat, InvoiceValue, ExtraDiscount })
                box.TextChanged += (s, e) => { _pendingGrn = null; ShowTotals(); };
            DueDate.TextChanged += (s, e) => _pendingGrn = null;
            CashBill.CheckedChanged += (s, e) => _pendingGrn = null;
            // an edited header is a new record, not a retry of the one that failed to confirm
            InvoiceNo.TextChanged += (s, e) => _pendingGrn = null;
            InvoiceDate.TextChanged += (s, e) => _pendingGrn = null;
            Suppliers.SelectedIndexChanged += (s, e) =>
            {
                if (!_loading) Payee.Text = (Suppliers.SelectedItem as Supplier)?.ChequePayee ?? "";
                SupplierChanged();
                if (!_loading) RefreshDealer();
            };
            Lines = Make.Grid("Item:200", "Batch:90", "Expiry:108", "Received:135:r", "Bonus:62:r", "Cost:80:r", "Sell:80:r", "Disc %:72:r", "Amount:90:r", "MRP:105:r");
            Theme.DisableSort(Lines);     // the lines are recalculated by position
            ColumnFit.Keep(Lines, 0, 180, "MRP", "Disc %", "Bonus", "Sell");

            Controls.Add(Make.Fill(Lines));
            Outstanding = Make.Grid("Still to come:140", "Qty:60:r");
            Outstanding.ItemActivate += (s, e) => Run(EnterOrderLine);
            _orderTitle = new Label { Dock = DockStyle.Top, Height = 40, ForeColor = Theme.Muted, AutoEllipsis = true };
            OrderPanel = new Panel { Dock = DockStyle.Right, Width = 230, Padding = new Padding(10, 0, 0, 0), Visible = false };
            OrderPanel.Controls.Add(Make.Fill(Outstanding));
            OrderPanel.Controls.Add(_orderTitle);
            OverNote = new Label { Dock = DockStyle.Bottom, Height = 56, ForeColor = Theme.Danger, AutoEllipsis = true, Visible = false };
            OrderPanel.Controls.Add(OverNote);
            OrderPanel.Controls.Add(Make.Row(DockStyle.Bottom, Theme.KeyHint(Make.Button("Enter line", () => Run(EnterOrderLine), Theme.Accent), "F2"),
                Theme.KeyHint(Make.Button("Unlink order", LeaveOrder), "F4")));
            Controls.Add(OrderPanel);      // added second, so it sits beside the lines and below the rows above them
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Item / supplier's code / barcode", Item, 210), InPacks, Make.Button("Add line", () => Run(AddLine)),
                Theme.KeyHint(Make.Button("Remove line", RemoveLine), "Del"), Make.Button("New item", () => Run(NewItem))));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Invoice gross (Rs)", Gross, 100), Make.Field("Discount (Rs)", Discount, 90),
                Make.Field("VAT (Rs)", Vat, 75), Make.Field("Invoice net (Rs)", InvoiceValue, 100), Make.Field("Discount not on lines", ExtraDiscount, 140),
                Make.Field("Due (blank = credit days)", DueDate, 160)));
            Controls.Add(Dealer);
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Supplier", Suppliers), Make.Button("New supplier", () => Run(NewSupplier)),
                Make.Field("Invoice no", InvoiceNo), Make.Field("Invoice date", InvoiceDate, 120), CashBill));
            Controls.Add(Totals);
            var cheque = new Control[] { Make.Field("Cheque no", ChequeNo, 90), Make.Field("Date (blank = today)", ChequeDate, 120), Make.Field("Payable to", Payee, 130) };
            var method = Make.Field("Paid by", PaidMethod, 100);
            var bottom = Make.Row(DockStyle.Bottom, Make.Button("Save and add to stock", () => Run(Save), Color.DarkGreen), PaidNowBox, AtCashierBox, method);
            bottom.Controls.AddRange(cheque);
            void ShowPaid()
            {
                method.Visible = PaidNowBox.Checked;
                foreach (var c in cheque) c.Visible = PaidNowBox.Checked && (string)PaidMethod.SelectedItem == "cheque";
            }
            // one or the other; neither ticked is pay later
            PaidNowBox.CheckedChanged += (s, e) => { if (PaidNowBox.Checked) AtCashierBox.Checked = false; ShowPaid(); };
            AtCashierBox.CheckedChanged += (s, e) => { if (AtCashierBox.Checked) PaidNowBox.Checked = false; };
            PaidMethod.SelectedIndexChanged += (s, e) => ShowPaid();
            ShowPaid();
            Controls.Add(bottom);
            ShowTotals();
        }

        public override void Activated() => Run(async () =>
        {
            int? order = _chosenOrder;
            _chosenOrder = null;
            await LoadSuppliers();
            if (order != null) await ReceiveOrder(order.Value);
        });

        /// <summary>"po:12" from the purchase orders screen.</summary>
        public override void Choose(string filter)
            => _chosenOrder = filter != null && filter.StartsWith("po:") && int.TryParse(filter.Substring(3), out int id) ? id : (int?)null;

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.Delete && Lines.Focused) { RemoveLine(); return true; }
            if ((key != Keys.F2 && key != Keys.F4) || _order == null) return false;
            if (key == Keys.F2) Run(EnterOrderLine);
            else LeaveOrder();
            return true;
        }

        /// <summary>Fills the supplier and lists what is still to come; batch, expiry and cost are entered from the goods.</summary>
        internal async Task ReceiveOrder(int id)
        {
            var order = await Api.Get<PurchaseOrderDto>("purchase-orders/" + id);
            if (Received.Count > 0 && _order?.Id != id)
            {
                if (!Ui.ConfirmDestructive($"There are lines not yet saved. Clear them and receive {order.PoNo}?")) return;
                Received.Clear();
                Lines.Items.Clear();
            }
            var supplier = Suppliers.Items.Cast<Supplier>().FirstOrDefault(s => s.Id == order.SupplierId);
            if (supplier == null) { Ui.Error($"The supplier of {order.PoNo} is not in use."); return; }
            _order = order;
            _pendingGrn = null;
            _lineSupplier = supplier.Id;
            Suppliers.SelectedItem = supplier;
            ShowOutstanding();
            ShowTotals();
            Say($"Receiving {order.PoNo} from {order.Supplier}: enter each item as it was delivered.");
        }

        private void ShowOutstanding()
        {
            OrderPanel.Visible = _order != null;
            Outstanding.Items.Clear();
            string over = MoreThanOrdered();
            OverNote.Text = over;
            OverNote.Visible = over != "";
            if (_order == null) return;
            foreach (var l in _order.Lines.Where(l => l.Outstanding > 0 && Received.All(r => r.Request.ItemId != l.ItemId)))
                Outstanding.Add(l, l.Name, l.Outstanding);
            _orderTitle.Text = $"Order {_order.PoNo}\n" + (Outstanding.Items.Count == 0 ? "Every item has been entered." : "Pick an item, then Enter line.");
        }

        private string MoreThanOrdered()
        {
            if (_order == null) return "";
            var over = from line in _order.Lines
                       let units = Received.Where(r => r.Request.ItemId == line.ItemId).Sum(r => r.Request.Packs == null
                           ? r.Request.ReceivedQty : (long)r.Request.Packs.Value * (r.Request.PackSize ?? 1) + (r.Request.LooseQty ?? 0))
                       where units > line.Outstanding
                       select $"{line.Name} (+{units - line.Outstanding})";
            string list = string.Join(", ", over);
            return list == "" ? "" : "More than ordered: " + list;
        }

        private void LeaveOrder()
        {
            _order = null;
            _pendingGrn = null;
            ShowOutstanding();
        }

        internal async Task EnterOrderLine()
        {
            var line = Outstanding.Selected<PurchaseOrderLineDto>() ?? Outstanding.Items.Cast<ListViewItem>().FirstOrDefault()?.Tag as PurchaseOrderLineDto;
            if (line == null) return;
            var item = await Api.Get<ItemDto>("items/" + line.ItemId);
            await EnterLine(item, Suppliers.SelectedItem as Supplier, line.Outstanding);
        }

        internal async Task LoadSuppliers()
        {
            var keep = (Suppliers.SelectedItem as Supplier)?.Id;
            var r = await Api.Get<JObject>("suppliers");
            _loading = true;
            Suppliers.Items.Clear();
            foreach (var s in r["suppliers"]) Suppliers.Items.Add(s.ToObject<Supplier>());
            Suppliers.SelectedItem = Suppliers.Items.Cast<Supplier>().FirstOrDefault(s => s.Id == keep);
            _loading = false;
            // a one-off payee or cheque date belongs to that entry only
            Payee.Text = (Suppliers.SelectedItem as Supplier)?.ChequePayee ?? "";
            ChequeDate.Clear();
            await ShowDealer();
        }

        internal async Task ShowDealer()
        {
            var supplier = Suppliers.SelectedItem as Supplier;
            Dealer.Text = "";
            if (supplier == null) return;
            var c = await Api.Get<SupplierCreditDto>($"suppliers/{supplier.Id}/credit");
            if ((Suppliers.SelectedItem as Supplier)?.Id != supplier.Id) return;      // another was chosen meanwhile
            bool over = c.CreditLimitCents > 0 && c.OutstandingCents > c.CreditLimitCents;
            Dealer.Text = $"Last GRN: {(c.LastGrnNo == null ? "none" : c.LastGrnNo.ToString())}     Outstanding: Rs {Money.Format(c.OutstandingCents)}     " +
                          $"Credit limit: {(c.CreditLimitCents == 0 ? "none" : "Rs " + Money.Format(c.CreditLimitCents))}" + (over ? "     OVER THE LIMIT" : "");
            Dealer.ForeColor = over ? Theme.Danger : Theme.Muted;
        }

        // not through Run: the choice can change while another action of this screen is still going
        private async void RefreshDealer()
        {
            try { await ShowDealer(); }
            catch (ApiException ex) { Say(ex.Message); }
        }

        /// <summary>
        /// A warning only: staff may carry on (owner, 2026-12-30). Goods paid now add nothing to what is owed.
        /// False when the user chooses not to go on.
        /// </summary>
        private async Task<bool> WithinCreditLimit(Supplier supplier, string invoiceNo, long net, bool paidNow)
        {
            var c = await Api.Get<SupplierCreditDto>($"suppliers/{supplier.Id}/credit");
            long added = paidNow ? 0 : net;
            if (c.CreditLimitCents == 0 || c.OutstandingCents + added <= c.CreditLimitCents) return true;
            // a try whose answer was lost may already be part of what is owed
            if (_pendingGrn != null && (await Api.Get<EarlierGrnsDto>($"grns/check?supplier_id={supplier.Id}&invoice_no={Uri.EscapeDataString(invoiceNo)}"))
                    .Grns.Any(g => g.Id == _pendingGrn)) return true;
            return Ui.ConfirmDestructive($"CREDIT LIMIT PASSED\n\n{supplier.Name}\nCredit limit: Rs {Money.Format(c.CreditLimitCents)}\n" +
                              $"Owed now: Rs {Money.Format(c.OutstandingCents)}\n" +
                              (paidNow ? "These goods are paid now." : $"With these goods: Rs {Money.Format(c.OutstandingCents + added)}") +
                              "\n\nSave the goods received anyway?");
        }

        /// <summary>Codes and names typed from one supplier's invoice must not be learnt for another.</summary>
        private void SupplierChanged()
        {
            if (_loading || !(Suppliers.SelectedItem is Supplier now)) return;
            _pendingGrn = null;
            bool another = Received.Count > 0 && _lineSupplier != null && _lineSupplier != now.Id;
            _lineSupplier = now.Id;
            if (_order != null && _order.SupplierId != now.Id) LeaveOrder();
            if (!another) return;
            if (Ui.ConfirmDestructive("The lines were entered for another supplier. Clear them?\n\nNo keeps them, without the supplier's codes and names."))
            {
                Received.Clear();
                Lines.Items.Clear();
                ShowTotals();
                ShowOutstanding();
            }
            else
                foreach (var line in Received) line.Request.SupplierCode = line.Request.SupplierName = null;
        }

        internal async Task NewSupplier()
        {
            var v = Ui.Ask("New supplier", new[] { Field.Text("name", "Name"), Field.Text("phone", "Phone"), Field.Text("address", "Address"), Field.Text("credit", "Credit days (0 = none)", "0"), Field.Text("payee", "Cheques payable to") });
            if (v == null) return;
            if (!int.TryParse(v["credit"], out int credit) || credit < 0 || credit > 365) { Ui.Error("Credit days must be 0 to 365."); return; }
            var made = await Api.Post<Supplier>("suppliers", new CreateSupplierRequest { Name = v["name"], Phone = v["phone"], Address = v["address"], CreditDays = credit, ChequePayee = v["payee"] });
            await LoadSuppliers();
            Suppliers.SelectedItem = Suppliers.Items.Cast<Supplier>().FirstOrDefault(s => s.Id == made.Id);
        }

        internal async Task NewItem()
        {
            var code = await CreateItem(Api);
            if (code == null) return;
            Item.Text = code;
            Say($"Item {code} created.");
        }

        /// <summary>Asks for a new item and saves it. Returns its code, or null if nothing was made.</summary>
        internal static async Task<string> CreateItem(Api api)
        {
            var v = Ui.Ask("New item", new[]
            {
                Field.Text("code", "Item code"), Field.Text("name", "Name"), Field.Text("generic", "Generic name"),
                Field.Text("unit", "Unit", "tablet"), Field.Text("pack", "Pack size", "1"), Field.Text("barcode", "Barcode"),
                Field.Text("discount", "Max discount % (0 = shop limit)", "0"),
                Field.Flag("schedule3", "Schedule III"), Field.Flag("nonreturn", "Cannot be returned")
            });
            if (v == null) return null;
            if (!int.TryParse(v["pack"], out int pack) || pack < 1 || !Money.TryParse(v["discount"], out long bps) || bps > 10000)
            {
                Ui.Error("Pack size must be 1 or more and discount between 0 and 100.");
                return null;
            }
            await api.Post<JObject>("items", new CreateItemRequest
            {
                Code = v["code"], Name = v["name"], GenericName = v["generic"], UnitName = v["unit"], PackSize = pack,
                Barcode = v["barcode"], AllowedDiscountBps = (int)bps, IsSchedule3 = v["schedule3"] == "1", IsNonReturnable = v["nonreturn"] == "1"
            });
            return v["code"];
        }

        /// <summary>
        /// Our code or barcode first, then what this supplier calls it, then the only search hit. Null item: nothing
        /// matched; cancelled: the user was asked which item and gave no answer.
        /// </summary>
        private async Task<(ItemDto Item, bool Cancelled)> Find(string q, Supplier supplier)
        {
            // the search puts an exact code first, then a barcode, so two results are enough
            var found = await Api.Get<ItemSearchResponse>("items/search?limit=2&q=" + Uri.EscapeDataString(q));
            var item = found.Items.FirstOrDefault(i => string.Equals(i.Code, q, StringComparison.OrdinalIgnoreCase))
                       ?? found.Items.FirstOrDefault(i => i.Id == found.BarcodeItemId);
            if (item != null) return (item, false);
            if (supplier != null)
            {
                var named = (await Api.Get<SupplierItemsDto>($"suppliers/{supplier.Id}/items?q=" + Uri.EscapeDataString(q))).Items;
                var byCode = named.Where(n => string.Equals(n.SupplierCode, q, StringComparison.OrdinalIgnoreCase)).ToList();
                if (byCode.Count > 0) named = byCode;
                if (named.Count == 1) return (await Api.Get<ItemDto>("items/" + named[0].ItemId), false);
                if (named.Count > 1)
                {
                    var choices = new List<ItemDto>();
                    foreach (var n in named) choices.Add(await Api.Get<ItemDto>("items/" + n.ItemId));
                    var labels = choices.Select(c => c.Code + " - " + c.Name).ToArray();
                    var v = Ui.Ask($"{supplier.Name} uses this for more than one item", new[] { Field.Choice("item", "Which item?", labels) });
                    int at = v == null ? -1 : Array.IndexOf(labels, v["item"]);
                    return at < 0 ? (null, true) : (choices[at], false);
                }
            }
            return (found.Total == 1 ? found.Items[0] : null, false);
        }

        internal async Task AddLine()
        {
            string q = Item.Text.Trim();
            if (q.Length == 0) return;
            var supplier = Suppliers.SelectedItem as Supplier;
            var (item, cancelled) = await Find(q, supplier);
            if (cancelled) return;
            if (item == null) { Ui.Error("No single match. Scan the barcode, type the exact code, or create a new item."); return; }
            await EnterLine(item, supplier, _order?.Lines.FirstOrDefault(l => l.ItemId == item.Id)?.Outstanding ?? 0);
        }

        /// <summary>The line form for one item; <paramref name="expected"/> units from the order are offered as the quantity.</summary>
        private async Task EnterLine(ItemDto item, Supplier supplier, int expected)
        {
            SupplierItem known = supplier == null ? null
                : (await Api.Get<SupplierItemsDto>($"suppliers/{supplier.Id}/items?item_id={item.Id}")).Items.FirstOrDefault();

            using (var form = new GrnLineForm(item, InPacks.Checked, known, null))
            {
                if (expected > 0 && Received.All(r => r.Request.ItemId != item.Id))
                {
                    int each = InPacks.Checked ? Math.Max(1, item.PackSize) : 1;
                    form.Box("received").Text = (expected / each).ToString(CultureInfo.InvariantCulture);
                    if (expected % each == 0) form.Box("ordered").Text = form.Box("received").Text;
                    else form.Box("loose").Text = (expected % each).ToString(CultureInfo.InvariantCulture);
                }
                GrnLineForm.Open(form);
                if (form.Result.Count == 0) return;
                int lineNo = ++_lineNo;
                _lineSupplier = supplier?.Id;
                foreach (var request in form.Result)
                {
                    request.LineNo = lineNo;
                    var line = new ReceivedLine { Name = item.Name, Request = request };
                    Received.Add(line);
                    int size = request.PackSize ?? 1, loose = request.LooseQty ?? 0;
                    string received = request.Packs == null ? request.ReceivedQty.ToString()
                        : $"{(long)request.Packs * size + loose} ({request.Packs} x {size}{(loose > 0 ? " + " + loose : "")})";
                    string mrp = request.RetailPriceCents == null ? ""
                        : Money.Format(request.RetailPriceCents.Value) + (request.RetailPerUnit ? " /unit" : " /pack");
                    long free = request.FreeQty + (long)(request.FreePacks ?? 0) * size;
                    Lines.Add(line, line.Name, request.BatchNo, request.ExpiryDate, received, free, "", Money.Format(request.SellingPriceCents),
                        request.DiscountBps == 0 ? "" : Money.Format(request.DiscountBps), "", mrp);
                }
            }
            _pendingGrn = null;
            ShowTotals();
            ShowOutstanding();
            Item.Clear();
            Item.Focus();
        }

        private List<GrnAmount> Amounts() => GrnMath.Lines(Received.Select(r => r.Request).ToList());

        /// <summary>Reads the figures typed from the paper; blank discounts are zero, blank gross and net are not given.</summary>
        private bool Paper(out long? gross, out long discount, out long? net, out long extra, out long vat)
        {
            bool Read(TextBox box, out long? cents)
            {
                cents = null;
                if (box.Text.Trim() == "") return true;
                if (!Money.TryParse(box.Text, out long value)) return false;
                cents = value;
                return true;
            }
            bool ok = Read(Gross, out gross) & Read(Discount, out long? d) & Read(InvoiceValue, out net) & Read(ExtraDiscount, out long? x) & Read(Vat, out long? v);
            discount = d ?? 0;
            extra = x ?? 0;
            vat = v ?? 0;
            return ok;
        }

        /// <summary>The lines' cost and amount, their totals, and how they differ from the invoice.</summary>
        private void ShowTotals()
        {
            var amounts = Amounts();
            for (int i = 0; i < amounts.Count && i < Lines.Items.Count; i++)
            {
                Lines.Items[i].SubItems[5].Text = Money.Format(amounts[i].UnitCost);
                Lines.Items[i].SubItems[8].Text = Money.Format(amounts[i].Net);
            }
            bool ok = Paper(out var gross, out long discount, out var net, out long extra, out long vat);
            long ours = amounts.Sum(a => a.Amount), off = amounts.Sum(a => a.Discount) + extra;
            string difference = !ok ? "Check the invoice figures."
                : amounts.Count == 0 ? null
                : gross == null || net == null ? "Enter the gross and net from the invoice."
                : GrnMath.Mismatch(amounts, extra, gross, discount, net, vat);
            Totals.Text = $"Lines: gross Rs {Money.Format(ours)}, discount Rs {Money.Format(off)}, " +
                          (vat == 0 ? "" : $"VAT Rs {Money.Format(vat)}, ") + $"net Rs {Money.Format(ours - off + vat)}" +
                          (difference == null ? amounts.Count > 0 ? " - matches the invoice." : "" : "\n" + difference);
            Totals.ForeColor = difference == null ? Theme.Muted : Theme.Danger;
            ColumnFit.Fit(Lines);
        }

        private void RemoveLine()
        {
            var line = Lines.Selected<ReceivedLine>();
            if (line == null) return;
            Received.Remove(line);
            _pendingGrn = null;
            Lines.Items.Remove(Lines.SelectedItems[0]);
            ShowTotals();
            ShowOutstanding();
        }

        internal async Task Save()
        {
            var supplier = Suppliers.SelectedItem as Supplier;
            if (supplier == null || InvoiceNo.Text.Trim() == "" || Received.Count == 0)
            {
                Ui.Error("Choose a supplier, enter the invoice number and add at least one line.");
                return;
            }
            if (!Paper(out var gross, out long discount, out var net, out long extra, out long vat) || gross == null || net == null)
            {
                Ui.Error("Enter the gross, discount and net as printed on the invoice.");
                return;
            }
            string mismatch = GrnMath.Mismatch(Amounts(), extra, gross, discount, net, vat);
            if (mismatch != null) { Ui.Error("The lines do not match the invoice.\n" + mismatch); return; }
            PaidNow paid = null;
            if (PaidNowBox.Checked)
            {
                paid = new PaidNow { Method = (string)PaidMethod.SelectedItem };
                if (paid.Method == "cheque")
                {
                    paid.ChequeNo = ChequeNo.Text.Trim();
                    paid.ChequeDate = ChequeDate.Text.Trim();
                    paid.Payee = Payee.Text.Trim();
                    if (paid.ChequeNo == "") { Ui.Error("Enter the cheque number, or untick Paid now."); return; }
                }
            }

            string invoiceNo = InvoiceNo.Text.Trim(), invoiceDate = InvoiceDate.Text.Trim();
            if (!await WithinCreditLimit(supplier, invoiceNo, net.Value, paid != null)) return;
            var shop = await Api.Get<ShopDto>("shop");      // before saving, so the number can always be printed
            string note = "";
            // if confirming failed last time, confirm the same record instead of creating another
            if (_pendingGrn == null)
            {
                var earlier = (await Api.Get<EarlierGrnsDto>($"grns/check?supplier_id={supplier.Id}&invoice_no={Uri.EscapeDataString(invoiceNo)}")).Grns;
                if (earlier.Count > 0 && !Ui.ConfirmDestructive($"Invoice {invoiceNo} of {supplier.Name} was already received as GRN " +
                        string.Join(", ", earlier.Select(e => $"{e.Id} (dated {e.InvoiceDate})")) + ". Receive it again?")) return;

                var made = await Api.Post<JObject>("grns", new CreateGrnRequest
                {
                    SupplierId = supplier.Id, InvoiceNo = invoiceNo, InvoiceDate = invoiceDate,
                    InvoiceGrossCents = gross, InvoiceDiscountCents = discount, ExtraDiscountCents = extra, InvoiceTotalCents = net, VatCents = vat, CashBill = CashBill.Checked,
                    DueDate = DueDate.Text.Trim() == "" ? null : DueDate.Text.Trim(),
                    Lines = Received.Select(r => r.Request).ToList(), PurchaseOrderId = _order?.Id
                });
                _pendingGrn = (int)made["id"];
                long rounding = (long)made["rounding_cents"];
                if (rounding != 0)
                    note = $"\nUnit costs are rounded to the cent: they add up to Rs {Money.Format(Math.Abs(rounding))} " +
                           (rounding > 0 ? "less" : "more") + " than the invoice lines.";
            }
            string paidBy, added = $"{Received.Count} line(s) added to stock.";
            try
            {
                var confirmed = await Api.Post<JObject>($"grns/{_pendingGrn}/confirm", new ConfirmGrnRequest { PaidNow = paid, PayAtCashier = AtCashierBox.Checked });
                paidBy = (long?)confirmed["payment_id"] == null ? null      // left out or null: nothing was paid
                    : paid.Method == "cheque" ? "cheque " + paid.ChequeNo : "cash";
                if (paidBy != null) note = $"\nPaid now by {paidBy}: Rs {Money.Format(net.Value)}." + note;
                else if (AtCashierBox.Checked) note = $"\nTo be paid at the cashier: Rs {Money.Format(net.Value)}." + note;
            }
            catch (ApiException ex) when (ex.Code == "already_confirmed")
            {
                // an earlier try was saved and only its answer was lost: say what was recorded then
                var saved = (await Api.Get<JObject>($"grns/check?supplier_id={supplier.Id}&invoice_no={Uri.EscapeDataString(invoiceNo)}"))["grns"]
                    .FirstOrDefault(g => (int)g["id"] == _pendingGrn);
                if (saved == null) throw;
                long amount = (long)saved["paid_cents"];
                paidBy = amount == 0 ? null : (string)saved["paid_method"] == "cheque" ? "cheque " + saved["cheque_no"] : (string)saved["paid_method"];
                added = $"This invoice was already saved as GRN {_pendingGrn}. Do not enter it again.";
                note = paidBy == null ? (bool?)saved["pay_at_cashier"] == true ? "\nIt is to be paid at the cashier."
                        : "\nNo payment is recorded against it: it shows as owed to the supplier."
                    : $"\nIt is recorded as paid by {paidBy}: Rs {Money.Format(amount)}. Do not pay it again.";
            }

            string overOrder = MoreThanOrdered();
            if (overOrder != "") note += "\n" + overOrder;
            int grn = _pendingGrn.Value;
            _pendingGrn = null;
            Received.Clear();
            Lines.Items.Clear();
            foreach (var box in new[] { InvoiceNo, Gross, Discount, Vat, InvoiceValue, ExtraDiscount, DueDate, ChequeNo }) box.Clear();
            CashBill.Checked = PaidNowBox.Checked = AtCashierBox.Checked = false;
            LeaveOrder();
            ShowTotals();
            Say($"Goods received note {grn} added to stock.");
            using (var saved = new GrnSavedForm(grn, added + note,
                       async () =>
                       {
                           if (Printing.TryPrint("GRN " + grn, Printing.GrnSlip(grn, supplier.Name, invoiceNo, invoiceDate, net.Value, shop, vat, paidBy)))
                               await PrintLog.Add(Api, "grn", grn.ToString());
                       }))
                GrnSavedForm.Open(saved);
            await LoadSuppliers();      // the payee as the supplier has it now
        }
    }
}
