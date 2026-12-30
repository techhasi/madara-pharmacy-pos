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
        internal readonly TextBox InvoiceNo, InvoiceDate, Item;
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
            // an edited header is a new record, not a retry of the one that failed to confirm
            InvoiceNo.TextChanged += (s, e) => _pendingGrn = null;
            InvoiceDate.TextChanged += (s, e) => _pendingGrn = null;
            Suppliers.SelectionChangeCommitted += (s, e) => _pendingGrn = null;
            Lines = Make.Grid("Item:240", "Batch:90", "Expiry:108", "Received:70:r", "Free:50:r", "Cost:80:r", "Sell:80:r");

            Controls.Add(Make.Fill(Lines));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Item code / barcode", Item), Make.Button("Add line", () => Run(AddLine)),
                Make.Button("Remove line", RemoveLine), Make.Button("New item", () => Run(NewItem))));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Supplier", Suppliers), Make.Button("New supplier", () => Run(NewSupplier)),
                Make.Field("Invoice no", InvoiceNo), Make.Field("Date", InvoiceDate, 120)));
            Controls.Add(Make.Row(DockStyle.Bottom, Make.Button("Save and add to stock", () => Run(Save), Color.DarkGreen)));
        }

        public override void Activated() => Run(LoadSuppliers);

        internal async Task LoadSuppliers()
        {
            var keep = (Suppliers.SelectedItem as Supplier)?.Id;
            var r = await Api.Get<JObject>("suppliers");
            Suppliers.Items.Clear();
            foreach (var s in r["suppliers"]) Suppliers.Items.Add(s.ToObject<Supplier>());
            Suppliers.SelectedItem = Suppliers.Items.Cast<Supplier>().FirstOrDefault(s => s.Id == keep);
        }

        internal async Task NewSupplier()
        {
            var v = Ui.Ask("New supplier", new[] { Field.Text("name", "Name"), Field.Text("phone", "Phone"), Field.Text("address", "Address") });
            if (v == null) return;
            var made = await Api.Post<Supplier>("suppliers", new CreateSupplierRequest { Name = v["name"], Phone = v["phone"], Address = v["address"] });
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

        internal async Task AddLine()
        {
            string q = Item.Text.Trim();
            if (q.Length == 0) return;
            var found = await Api.Get<ItemSearchResponse>("items/search?limit=2&q=" + Uri.EscapeDataString(q));
            var item = found.Items.FirstOrDefault(i => i.Id == found.BarcodeItemId || string.Equals(i.Code, q, StringComparison.OrdinalIgnoreCase))
                       ?? (found.Total == 1 ? found.Items[0] : null);
            if (item == null) { Ui.Error("No single match. Scan the barcode, type the exact code, or create a new item."); return; }

            string Price(long cents) => cents > 0 ? Money.Format(cents) : "";
            var v = Ui.Ask(item.Name, new[]
            {
                Field.Text("batch", "Batch no"), Field.Text("expiry", "Expiry (yyyy-mm-dd)"), Field.Text("ordered", "Ordered qty"),
                Field.Text("received", "Received qty"), Field.Text("free", "Free qty", "0"), Field.Text("cost", "Unit cost (Rs)"),
                Field.Text("sell", "Selling price (Rs)", Price(item.SellingPriceCents)),
                Field.Text("wholesale", "Wholesale price (Rs)", Price(item.WholesalePriceCents))
            });
            if (v == null) return;

            string wholesaleText = v["wholesale"].Trim() == "" ? v["sell"] : v["wholesale"];
            if (!int.TryParse(v["received"], out int received) || received < 0 ||
                !int.TryParse(v["free"], out int free) || free < 0 || received + free == 0 ||
                !Money.TryParse(v["cost"], out long cost) || !Money.TryParse(v["sell"], out long sell) || sell == 0 ||
                !Money.TryParse(wholesaleText, out long wholesale) || v["batch"].Trim() == "" ||
                !DateTime.TryParseExact(v["expiry"].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
            {
                Ui.Error("Check batch, expiry (yyyy-mm-dd), quantities and prices.");
                return;
            }
            if (!int.TryParse(v["ordered"], out int ordered) || ordered < 0) ordered = received;
            if (expiry < DateTime.Today && !Ui.Confirm("This batch has already expired. Record it anyway?")) return;

            var line = new ReceivedLine
            {
                Name = item.Name,
                Request = new GrnLineRequest
                {
                    ItemId = item.Id, BatchNo = v["batch"].Trim(), ExpiryDate = v["expiry"].Trim(), OrderedQty = ordered,
                    ReceivedQty = received, FreeQty = free, UnitCostCents = cost, SellingPriceCents = sell, WholesalePriceCents = wholesale
                }
            };
            Received.Add(line);
            _pendingGrn = null;
            Lines.Add(line, line.Name, v["batch"], v["expiry"], received, free, Money.Format(cost), Money.Format(sell));
            Item.Clear();
            Item.Focus();
        }

        private void RemoveLine()
        {
            var line = Lines.Selected<ReceivedLine>();
            if (line == null) return;
            Received.Remove(line);
            _pendingGrn = null;
            Lines.Items.Remove(Lines.SelectedItems[0]);
        }

        internal async Task Save()
        {
            var supplier = Suppliers.SelectedItem as Supplier;
            if (supplier == null || InvoiceNo.Text.Trim() == "" || Received.Count == 0)
            {
                Ui.Error("Choose a supplier, enter the invoice number and add at least one line.");
                return;
            }
            // if confirming failed last time, confirm the same record instead of creating another
            if (_pendingGrn == null)
                _pendingGrn = (int)(await Api.Post<JObject>("grns", new CreateGrnRequest
                {
                    SupplierId = supplier.Id, InvoiceNo = InvoiceNo.Text.Trim(), InvoiceDate = InvoiceDate.Text.Trim(),
                    Lines = Received.Select(r => r.Request).ToList()
                }))["id"];
            await Api.Post<JObject>($"grns/{_pendingGrn}/confirm", new { });

            Say($"Goods received note {_pendingGrn} added to stock.");
            Ui.Info($"{Received.Count} line(s) added to stock.");
            _pendingGrn = null;
            Received.Clear();
            Lines.Items.Clear();
            InvoiceNo.Clear();
        }
    }
}
