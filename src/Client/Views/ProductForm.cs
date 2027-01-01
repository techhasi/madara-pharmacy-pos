using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>The product form of the old system: code and name, stock levels, prices and barcodes.</summary>
    public class ProductForm : Form
    {
        /// <summary>Shows the form; tests fill it in instead.</summary>
        internal static Func<ProductForm, Task> Open = form => { form.ShowDialog(); return Task.CompletedTask; };

        private readonly Api _api;
        private readonly int? _id;

        internal readonly TextBox Code, ProductName, Generic, Manufacturer, Unit, Pack, Rack, Min, Max, Notice, Selling, Wholesale, Cost, Discount, Barcode;
        internal readonly CheckBox Schedule3, NonReturnable, Active;
        internal readonly ListBox Barcodes;
        internal readonly Button SaveButton;
        private bool _saving;

        public bool Saved { get; private set; }
        public string SavedCode => Code.Text.Trim();

        /// <param name="item">Null to make a new product.</param>
        public ProductForm(Api api, ItemDetailDto item)
        {
            _api = api;
            _id = item?.Id;
            Text = item == null ? "New item" : "Edit item - " + item.Name;
            Font = Theme.Body;
            BackColor = Theme.Card;
            ForeColor = Theme.Ink;
            ClientSize = new Size(770, 655);      // every field in view on a 768 high screen
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            Icon = Brand.AppIcon;
            ShowInTaskbar = false;

            var body = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14, 6, 6, 6) };

            TextBox Box(string value) => new TextBox { Text = value ?? "", Font = Theme.Input };
            CheckBox Flag(string text, bool value) => new CheckBox { Text = text, Checked = value, AutoSize = true, Margin = new Padding(8, 24, 8, 4) };
            void Section(string title, params Control[] controls)
            {
                body.Controls.Add(new Label { Text = title, AutoSize = true, Font = Theme.Heading, Margin = new Padding(4, 8, 4, 2) });
                var row = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(720, 0), MinimumSize = new Size(720, 0) };
                row.Controls.AddRange(controls);
                body.Controls.Add(row);
            }
            string Price(long cents) => cents > 0 ? Money.Format(cents) : "";

            Code = Box(item?.Code);
            Code.ReadOnly = item != null;
            ProductName = Box(item?.Name);
            Generic = Box(item?.GenericName);
            Manufacturer = Box(item?.Manufacturer);
            Unit = Box(item?.UnitName ?? "tablet");
            Pack = Box((item?.PackSize ?? 1).ToString());
            Section("Code and name", Make.Field("Item code", Code, 150), Make.Field("Name", ProductName, 500),
                Make.Field("Generic name", Generic, 320), Make.Field("Manufacturer", Manufacturer, 330),
                Make.Field("Unit", Unit, 150), Make.Field("Pack size", Pack, 100));

            Rack = Box(item?.RackLocation);
            Min = Box((item?.MinStock ?? 0).ToString());
            Max = Box((item?.MaxStock ?? 0).ToString());
            Notice = Box((item?.ExpiryNoticeDays ?? 30).ToString());
            NonReturnable = Flag("Cannot be returned", item?.IsNonReturnable ?? false);
            Active = Flag("Active (can be sold)", item?.Active ?? true);
            Schedule3 = Flag("Schedule III", item?.IsSchedule3 ?? false);
            Section("Stock levels", Make.Field("Rack", Rack, 70), Make.Field("Minimum stock", Min, 100), Make.Field("Maximum stock", Max, 105),
                Make.Field("Expiry notice days", Notice, 125));
            // the tick boxes have their own short line under the fields, so the form does not have to scroll
            var flags = new FlowLayoutPanel { AutoSize = true, MinimumSize = new Size(720, 0), Margin = new Padding(3, 0, 3, 0) };
            foreach (var flag in new[] { NonReturnable, Schedule3, Active }) flag.Margin = new Padding(8, 2, 16, 2);
            flags.Controls.AddRange(new Control[] { NonReturnable, Schedule3 });
            if (item != null) flags.Controls.Add(Active);
            body.Controls.Add(flags);

            Selling = Box(Price(item?.SellingPriceCents ?? 0));
            Wholesale = Box(Price(item?.WholesalePriceCents ?? 0));
            Cost = Box(Price(item?.CostCents ?? 0));
            Discount = Box(Money.Format(item?.AllowedDiscountBps ?? 0));
            Section("Prices", Make.Field("Selling price (Rs)", Selling, 150), Make.Field("Wholesale price (Rs)", Wholesale, 150),
                Make.Field("Cost price (Rs)", Cost, 150), Make.Field("Allowed discount % (0 = shop)", Discount, 178));

            Barcode = Box("");
            Barcodes = new ListBox { Width = 230, Height = 76, Font = Theme.Input, BorderStyle = BorderStyle.FixedSingle };
            foreach (var b in item?.Barcodes ?? new List<string>()) Barcodes.Items.Add(b);
            // a scanner ends with Enter, which must add the barcode and not save the form
            Barcode.Enter += (s, e) => AcceptButton = null;
            Barcode.Leave += (s, e) => AcceptButton = SaveButton;
            Barcode.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddBarcode(); } };
            Section("Barcodes", Make.Field("Scan or type a barcode", Barcode, 220), Make.Button("Add barcode", AddBarcode), Barcodes,
                Theme.KeyHint(Make.Button("Remove", RemoveBarcode), "Del"));
            Barcodes.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) { e.Handled = true; RemoveBarcode(); } };

            SaveButton = Theme.KeyHint(Make.Button("Save", async () => await Save(), Theme.Accent), "Enter");
            var cancel = Theme.KeyHint(Make.Button("Cancel", Close), "Esc");
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 4, 12, 4) };
            bar.Controls.Add(cancel);
            bar.Controls.Add(SaveButton);
            Controls.Add(body);
            Controls.Add(bar);
            AcceptButton = SaveButton;
            CancelButton = cancel;
            Shown += (s, e) => Tabbing.ByPosition(this);
            ActiveControl = item == null ? Code : ProductName;
        }

        internal void AddBarcode()
        {
            string code = Barcode.Text.Trim();
            if (code.Length == 0) return;
            if (!Barcodes.Items.Contains(code)) Barcodes.Items.Add(code);
            Barcode.Text = "";
        }

        internal void RemoveBarcode()
        {
            if (Barcodes.SelectedIndex >= 0) Barcodes.Items.RemoveAt(Barcodes.SelectedIndex);
        }

        internal async Task Save()
        {
            if (_saving) return;
            AddBarcode();                   // one typed but not yet added is meant too

            bool Number(TextBox box, out int n) => int.TryParse(box.Text.Trim(), out n) && n >= 0;
            bool Price(TextBox box, out long cents)
            {
                cents = 0;
                return box.Text.Trim() == "" || Money.TryParse(box.Text, out cents);
            }

            if (SavedCode == "" || ProductName.Text.Trim() == "") { Ui.Error("Enter the item code and name."); return; }
            if (!Number(Pack, out int pack) || pack < 1 || !Number(Min, out int min) || !Number(Max, out int max) || !Number(Notice, out int notice))
            { Ui.Error("Pack size must be 1 or more; stock levels and days must be whole numbers."); return; }
            if (!Price(Selling, out long selling) || !Price(Wholesale, out long wholesale) || !Price(Cost, out long cost) ||
                !Price(Discount, out long discount) || discount > 10000)
            { Ui.Error("Check the prices; the discount must be between 0 and 100."); return; }

            var details = new UpdateItemRequest
            {
                Name = ProductName.Text, GenericName = Generic.Text, Manufacturer = Manufacturer.Text, RackLocation = Rack.Text,
                UnitName = Unit.Text, PackSize = pack, MinStock = min, MaxStock = max, ExpiryNoticeDays = notice,
                IsNonReturnable = NonReturnable.Checked, SellingPriceCents = selling, WholesalePriceCents = wholesale,
                CostCents = cost, AllowedDiscountBps = (int)discount, Barcodes = Barcodes.Items.Cast<string>().ToList()
            };

            _saving = true;
            try
            {
                if (_id == null)
                {
                    var made = await _api.Post<JObject>("items", new CreateItemRequest
                    {
                        Code = SavedCode, Name = details.Name, UnitName = Unit.Text, PackSize = pack,
                        IsSchedule3 = Schedule3.Checked, IsNonReturnable = NonReturnable.Checked, Details = details
                    });
                    if ((bool?)made["restored"] == true)
                        Ui.Info($"{details.Name} had been removed and is back, with its earlier details and prices.\nUse Edit to change them.");
                }
                else
                {
                    details.Active = Active.Checked;
                    details.IsSchedule3 = Schedule3.Checked;
                    await _api.Put<ItemDetailDto>("items/" + _id, details);
                }
                Saved = true;
                Close();
            }
            catch (ApiException ex) { Ui.Error(ex.Message); }
            finally { _saving = false; }
        }
    }
}
