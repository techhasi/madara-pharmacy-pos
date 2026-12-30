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
        internal readonly Label Totals;
        private int _lineNo;
        private int? _lineSupplier;         // whose codes the lines carry
        private bool _loading;
        internal readonly CheckBox InPacks;
        internal readonly ListView Lines;
        internal readonly List<ReceivedLine> Received = new List<ReceivedLine>();
        private int? _pendingGrn;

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
            Totals = new Label { Dock = DockStyle.Bottom, Height = 40, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft };
            InPacks = new CheckBox { Text = "Receive in packs", AutoSize = true, Margin = new Padding(8, 12, 4, 4) };
            foreach (var box in new[] { Gross, Discount, InvoiceValue, ExtraDiscount })
                box.TextChanged += (s, e) => { _pendingGrn = null; ShowTotals(); };
            DueDate.TextChanged += (s, e) => _pendingGrn = null;
            // an edited header is a new record, not a retry of the one that failed to confirm
            InvoiceNo.TextChanged += (s, e) => _pendingGrn = null;
            InvoiceDate.TextChanged += (s, e) => _pendingGrn = null;
            Suppliers.SelectedIndexChanged += (s, e) => SupplierChanged();
            Lines = Make.Grid("Item:200", "Batch:90", "Expiry:108", "Received:135:r", "Free:50:r", "Cost:80:r", "Sell:80:r", "Disc %:72:r", "Amount:90:r", "MRP:80:r");

            Controls.Add(Make.Fill(Lines));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Item / supplier's code / barcode", Item, 210), InPacks, Make.Button("Add line", () => Run(AddLine)),
                Make.Button("Remove line", RemoveLine), Make.Button("New item", () => Run(NewItem))));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Invoice gross (Rs)", Gross, 140), Make.Field("Discount (Rs)", Discount, 120),
                Make.Field("Invoice net (Rs)", InvoiceValue, 130), Make.Field("Discount not on lines", ExtraDiscount, 160),
                Make.Field("Due date (blank = credit days)", DueDate, 180)));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Supplier", Suppliers), Make.Button("New supplier", () => Run(NewSupplier)),
                Make.Field("Invoice no", InvoiceNo), Make.Field("Invoice date", InvoiceDate, 120)));
            Controls.Add(Totals);
            Controls.Add(Make.Row(DockStyle.Bottom, Make.Button("Save and add to stock", () => Run(Save), Color.DarkGreen)));
            ShowTotals();
        }

        public override void Activated() => Run(LoadSuppliers);

        internal async Task LoadSuppliers()
        {
            var keep = (Suppliers.SelectedItem as Supplier)?.Id;
            var r = await Api.Get<JObject>("suppliers");
            _loading = true;
            Suppliers.Items.Clear();
            foreach (var s in r["suppliers"]) Suppliers.Items.Add(s.ToObject<Supplier>());
            Suppliers.SelectedItem = Suppliers.Items.Cast<Supplier>().FirstOrDefault(s => s.Id == keep);
            _loading = false;
        }

        /// <summary>Codes and names typed from one supplier's invoice must not be learnt for another.</summary>
        private void SupplierChanged()
        {
            if (_loading || !(Suppliers.SelectedItem is Supplier now)) return;
            _pendingGrn = null;
            bool another = Received.Count > 0 && _lineSupplier != null && _lineSupplier != now.Id;
            _lineSupplier = now.Id;
            if (!another) return;
            if (Ui.Confirm("The lines were entered for another supplier. Clear them?\n\nNo keeps them, without the supplier's codes and names."))
            {
                Received.Clear();
                Lines.Items.Clear();
                ShowTotals();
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
            SupplierItem known = supplier == null ? null
                : (await Api.Get<SupplierItemsDto>($"suppliers/{supplier.Id}/items?item_id={item.Id}")).Items.FirstOrDefault();

            using (var form = new GrnLineForm(item, InPacks.Checked, known, null))
            {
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
                    long free = request.FreeQty + (long)(request.FreePacks ?? 0) * size;
                    Lines.Add(line, line.Name, request.BatchNo, request.ExpiryDate, received, free, "", Money.Format(request.SellingPriceCents),
                        request.DiscountBps == 0 ? "" : Money.Format(request.DiscountBps), "",
                        request.RetailPriceCents == null ? "" : Money.Format(request.RetailPriceCents.Value));
                }
            }
            _pendingGrn = null;
            ShowTotals();
            Item.Clear();
            Item.Focus();
        }

        private List<GrnAmount> Amounts() => GrnMath.Lines(Received.Select(r => r.Request).ToList());

        /// <summary>Reads the figures typed from the paper; blank discounts are zero, blank gross and net are not given.</summary>
        private bool Paper(out long? gross, out long discount, out long? net, out long extra)
        {
            bool Read(TextBox box, out long? cents)
            {
                cents = null;
                if (box.Text.Trim() == "") return true;
                if (!Money.TryParse(box.Text, out long value)) return false;
                cents = value;
                return true;
            }
            bool ok = Read(Gross, out gross) & Read(Discount, out long? d) & Read(InvoiceValue, out net) & Read(ExtraDiscount, out long? x);
            discount = d ?? 0;
            extra = x ?? 0;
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
            bool ok = Paper(out var gross, out long discount, out var net, out long extra);
            long ours = amounts.Sum(a => a.Amount), off = amounts.Sum(a => a.Discount) + extra;
            string difference = !ok ? "Check the invoice figures."
                : amounts.Count == 0 ? null
                : gross == null || net == null ? "Enter the gross and net from the invoice."
                : GrnMath.Mismatch(amounts, extra, gross, discount, net);
            Totals.Text = $"Lines: gross Rs {Money.Format(ours)}, discount Rs {Money.Format(off)}, net Rs {Money.Format(ours - off)}" +
                          (difference == null ? amounts.Count > 0 ? " - matches the invoice." : "" : "\n" + difference);
            Totals.ForeColor = difference == null ? Theme.Muted : Theme.Danger;
        }

        private void RemoveLine()
        {
            var line = Lines.Selected<ReceivedLine>();
            if (line == null) return;
            Received.Remove(line);
            _pendingGrn = null;
            Lines.Items.Remove(Lines.SelectedItems[0]);
            ShowTotals();
        }

        internal async Task Save()
        {
            var supplier = Suppliers.SelectedItem as Supplier;
            if (supplier == null || InvoiceNo.Text.Trim() == "" || Received.Count == 0)
            {
                Ui.Error("Choose a supplier, enter the invoice number and add at least one line.");
                return;
            }
            if (!Paper(out var gross, out long discount, out var net, out long extra) || gross == null || net == null)
            {
                Ui.Error("Enter the gross, discount and net as printed on the invoice.");
                return;
            }
            string mismatch = GrnMath.Mismatch(Amounts(), extra, gross, discount, net);
            if (mismatch != null) { Ui.Error("The lines do not match the invoice.\n" + mismatch); return; }

            string invoiceNo = InvoiceNo.Text.Trim(), invoiceDate = InvoiceDate.Text.Trim();
            var shop = await Api.Get<ShopDto>("shop");      // before saving, so the number can always be printed
            string note = "";
            // if confirming failed last time, confirm the same record instead of creating another
            if (_pendingGrn == null)
            {
                var earlier = (await Api.Get<EarlierGrnsDto>($"grns/check?supplier_id={supplier.Id}&invoice_no={Uri.EscapeDataString(invoiceNo)}")).Grns;
                if (earlier.Count > 0 && !Ui.Confirm($"Invoice {invoiceNo} of {supplier.Name} was already received as GRN " +
                        string.Join(", ", earlier.Select(e => $"{e.Id} (dated {e.InvoiceDate})")) + ". Receive it again?")) return;

                var made = await Api.Post<JObject>("grns", new CreateGrnRequest
                {
                    SupplierId = supplier.Id, InvoiceNo = invoiceNo, InvoiceDate = invoiceDate,
                    InvoiceGrossCents = gross, InvoiceDiscountCents = discount, ExtraDiscountCents = extra, InvoiceTotalCents = net,
                    DueDate = DueDate.Text.Trim() == "" ? null : DueDate.Text.Trim(),
                    Lines = Received.Select(r => r.Request).ToList()
                });
                _pendingGrn = (int)made["id"];
                long rounding = (long)made["rounding_cents"];
                if (rounding != 0)
                    note = $"\nUnit costs are rounded to the cent: they add up to Rs {Money.Format(Math.Abs(rounding))} " +
                           (rounding > 0 ? "less" : "more") + " than the invoice lines.";
            }
            await Api.Post<JObject>($"grns/{_pendingGrn}/confirm", new { });

            int grn = _pendingGrn.Value, count = Received.Count;
            _pendingGrn = null;
            Received.Clear();
            Lines.Items.Clear();
            foreach (var box in new[] { InvoiceNo, Gross, Discount, InvoiceValue, ExtraDiscount, DueDate }) box.Clear();
            ShowTotals();
            Say($"Goods received note {grn} added to stock.");
            using (var saved = new GrnSavedForm(grn, $"{count} line(s) added to stock." + note,
                       () => Printing.Print("GRN " + grn, Printing.GrnSlip(grn, supplier.Name, invoiceNo, invoiceDate, net.Value, shop))))
                GrnSavedForm.Open(saved);
        }
    }
}
