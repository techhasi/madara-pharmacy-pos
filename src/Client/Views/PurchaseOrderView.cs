using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Drawing;
using Color = System.Drawing.Color;

namespace Madara.Client.Views
{
    /// <summary>Orders to suppliers. An order changes no stock and no dues: goods received does.</summary>
    public class PurchaseOrderView : View
    {
        public override string Title => "Purchase orders";

        internal readonly ListView Orders, Lines;
        internal readonly FilterBar Filters;
        internal readonly Label Empty;
        private bool _selecting;        // the code is choosing a row and loads its lines itself

        public PurchaseOrderView(Api api) : base(api)
        {
            Orders = Make.Grid("Order:100", "Supplier:240", "Date:140", "Status:120", "Items:60:r", "Estimate Rs:110:r");
            Lines = Make.Grid("Code:80", "Item:230", "Ordered:80:r", "Packs:110:r", "Received:90:r", "Cost Rs:80:r", "Amount Rs:100:r");
            Filters = new FilterBar(() => Run(() => LoadData()), ("", "Open"), ("all", "All"));
            Empty = new Label { Dock = DockStyle.Top, Height = 24, ForeColor = Theme.Muted, Visible = false };
            // not through Run: a row is also selected while another action of this screen is still going
            Orders.SelectedIndexChanged += async (s, e) =>
            {
                if (_selecting || Orders.SelectedItems.Count == 0) return;
                try { await ShowLines(); }
                catch (ApiException ex) { Say(ex.Message); }
            };

            var lines = Make.Fill(Lines);
            var orders = Make.Fill(Orders);
            orders.Dock = DockStyle.Top;
            orders.Height = 210;
            Controls.Add(lines);
            Controls.Add(orders);
            Controls.Add(Empty);
            Controls.Add(Filters);
            Controls.Add(Make.Row(DockStyle.Top,
                Theme.KeyHint(Make.Button("New order", () => Run(New), Theme.Accent), "F2"),
                Theme.KeyHint(Make.Button("Edit", () => Run(Edit)), "F4"),
                Theme.KeyHint(Make.Button("Print", () => Run(Print)), "F9"),
                Theme.KeyHint(Make.Button("Save PDF", () => Run(SavePdf)), "F10"),
                Theme.KeyHint(Make.Button("Mark sent", () => Run(MarkSent)), "F5"),
                Theme.KeyHint(Make.Button("Receive", () => Run(Receive)), "F6"),
                Theme.KeyHint(Make.Button("Close order", () => Run(CloseOrder)), "F8"),
                Theme.KeyHint(Make.Button("Cancel order", () => Run(CancelOrder), Color.Firebrick), "Del")));
        }

        public override void Activated() => Run(() => LoadData());

        public override bool HandleKey(Keys key)
        {
            Func<Task> action = key == Keys.F2 ? New : key == Keys.F4 ? Edit : key == Keys.F9 ? Print : key == Keys.F10 ? SavePdf
                : key == Keys.F5 ? MarkSent : key == Keys.F6 ? Receive : key == Keys.F8 ? CloseOrder
                : key == Keys.Delete && Orders.Focused ? CancelOrder : (Func<Task>)null;
            if (action == null) return false;
            Run(action);
            return true;
        }

        private static string StatusText(string status)
            => status == "part_received" ? "Part received" : char.ToUpperInvariant(status[0]) + status.Substring(1);

        private PurchaseOrderDto Chosen => Orders.Selected<PurchaseOrderDto>();

        internal async Task LoadData(int? show = null)
        {
            int? keep = show ?? Chosen?.Id;
            var r = await Api.Get<PurchaseOrderList>("purchase-orders?status=" + (Filters.Current == "all" ? "all" : "open"));
            Orders.Items.Clear();
            Lines.Items.Clear();
            foreach (var o in r.Orders)
                Orders.Add(o, o.PoNo, o.Supplier, Fmt.Time(o.CreatedAt), StatusText(o.Status), o.LineCount, Money.Format(o.TotalCents));
            Theme.ApplySort(Orders);
            Empty.Visible = r.Orders.Count == 0;
            Empty.Text = Filters.Current == "all" ? "No purchase orders yet. Press F2, or use the Reorder screen."
                : "No open purchase orders. Press F2 for a new one, or use the Reorder screen.";
            Select(keep ?? r.Orders.FirstOrDefault()?.Id);
            await ShowLines();
        }

        private void Select(int? id)
        {
            _selecting = true;
            foreach (ListViewItem row in Orders.Items)
                if (((PurchaseOrderDto)row.Tag).Id == id) { row.Selected = true; row.EnsureVisible(); }
            _selecting = false;
        }

        private async Task<PurchaseOrderDto> Full()
        {
            var order = Chosen;
            if (order == null) { Ui.Info("Select an order first."); return null; }
            return await Api.Get<PurchaseOrderDto>("purchase-orders/" + order.Id);
        }

        internal async Task ShowLines()
        {
            var chosen = Chosen;
            if (chosen == null) { Lines.Items.Clear(); return; }
            var order = await Api.Get<PurchaseOrderDto>("purchase-orders/" + chosen.Id);
            if (Chosen?.Id != order.Id) return;        // another was chosen meanwhile
            Lines.Items.Clear();
            foreach (var l in order.Lines)
                Lines.Add(l, l.Code, l.Name, l.Qty, Packs(l.Qty, l.PackSize), l.ReceivedQty, Money.Format(l.UnitCostCents), Money.Format(l.AmountCents));
            Theme.ApplySort(Lines);
        }

        internal static string Packs(int qty, int size)
            => size <= 1 ? "" : qty % size == 0 ? $"{qty / size} x {size}" : $"{qty / size} x {size} + {qty % size}";

        internal async Task New()
        {
            using (var form = new PurchaseOrderForm(Api, null))
            {
                await PurchaseOrderForm.Open(form);
                if (form.Saved == null) return;
                await LoadData(form.Saved.Id);
                Say($"{form.Saved.PoNo} saved as a draft.");
            }
        }

        internal async Task Edit()
        {
            var order = await Full();
            if (order == null) return;
            if (order.Status != "draft") { Ui.Info("Only a draft order can be changed."); return; }
            using (var form = new PurchaseOrderForm(Api, order))
            {
                await PurchaseOrderForm.Open(form);
                if (form.Saved == null) return;
                await LoadData();
                Say($"{order.PoNo} saved.");
            }
        }

        internal async Task Print()
        {
            var order = await Full();
            if (order == null) return;
            var doc = PurchaseOrderPrint.Build(order, await Api.Get<ShopDto>("shop"));
            if (!PurchaseOrderPrint.Print(order.PoNo, doc)) return;
            await PrintLog.Add(Api, "purchase_order", order.PoNo);
            await OfferSent(order);
        }

        internal async Task SavePdf()
        {
            var order = await Full();
            if (order == null) return;
            var shop = await Api.Get<ShopDto>("shop");
            string path = ReportView.PickFile(order.PoNo + ".pdf");
            if (path == null) return;
            if (!PurchaseOrderPrint.Save(PurchaseOrderPrint.Build(order, shop), path)) return;
            Say($"{order.PoNo} saved to {path}.");
            await OfferSent(order);
        }

        private async Task OfferSent(PurchaseOrderDto order)
        {
            if (order.Status != "draft" || !Ui.ConfirmDestructive($"Mark {order.PoNo} as sent to {order.Supplier}? It can then no longer be changed.")) return;
            await Step(order.Id, "send", "marked as sent");
        }

        private async Task Step(int id, string step, string done)
        {
            var after = await Api.Post<PurchaseOrderDto>($"purchase-orders/{id}/{step}", new { });
            await LoadData();
            Say($"{after.PoNo} {done}.");
        }

        internal async Task MarkSent()
        {
            var order = await Full();
            if (order == null) return;
            if (order.Status != "draft") { Ui.Info("Only a draft order can be marked sent."); return; }
            await OfferSent(order);
        }

        internal async Task Receive()
        {
            var order = await Full();
            if (order == null) return;
            if (order.Status != "sent" && order.Status != "part_received")
            {
                Ui.Info(order.Status == "draft" ? "Mark the order as sent first (F5)." : "This order is no longer open.");
                return;
            }
            Go("Goods received", "po:" + order.Id);
        }

        internal async Task CloseOrder()
        {
            var order = await Full();
            if (order == null) return;
            if (order.Status != "part_received") { Ui.Info("Only a part received order can be closed."); return; }
            if (!Ui.ConfirmDestructive($"Close {order.PoNo}? The goods not yet received will no longer be expected.")) return;
            await Step(order.Id, "close", "closed");
        }

        internal async Task CancelOrder()
        {
            var order = await Full();
            if (order == null) return;
            if (order.Status != "draft" && order.Status != "sent") { Ui.Info("Only a draft or sent order can be cancelled."); return; }
            if (!Ui.ConfirmDestructive($"Cancel {order.PoNo} to {order.Supplier}?")) return;
            await Step(order.Id, "cancel", "cancelled");
        }
    }

    /// <summary>A new order, or a draft being changed: supplier, items and quantities in units.</summary>
    public class PurchaseOrderForm : Form
    {
        /// <summary>Shows the form; tests fill it in instead.</summary>
        internal static Func<PurchaseOrderForm, Task> Open = form => { form.ShowDialog(); return Task.CompletedTask; };

        private class Line { public int ItemId, Qty; public string Code, Name; }

        private readonly Api _api;
        private readonly PurchaseOrderDto _order;
        private readonly List<Line> _lines = new List<Line>();
        private bool _busy;
        internal readonly ComboBox Supplier;
        internal readonly TextBox Item, Qty, Note;
        internal readonly ListView Lines;
        internal PurchaseOrderDto Saved;

        public PurchaseOrderForm(Api api, PurchaseOrderDto order)
        {
            _api = api;
            _order = order;
            Text = order == null ? "New purchase order" : order.PoNo;
            Font = Theme.Body;
            BackColor = Theme.Card;
            ForeColor = Theme.Ink;
            ClientSize = new Size(640, 480);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            Icon = Brand.AppIcon;
            ShowInTaskbar = false;
            KeyPreview = true;
            Padding = new Padding(12);

            Supplier = Make.Combo(220);
            Item = Make.Box(200, () => Run(Add));
            Qty = Make.Box(80, () => Run(Add));
            Note = Make.Box(300);
            if (order != null)
            {
                Supplier.Items.Add(new NamedId { Id = order.SupplierId, Name = order.Supplier });
                Supplier.SelectedIndex = 0;
                Supplier.Enabled = false;
                Note.Text = order.Note;
                _lines.AddRange(order.Lines.Select(l => new Line { ItemId = l.ItemId, Qty = l.Qty, Code = l.Code, Name = l.Name }));
            }
            Lines = Make.Grid("Code:90", "Item:380", "Quantity:90:r");

            var save = Theme.KeyHint(Make.Button("Save", () => Run(Save), Theme.Accent), "F5");
            var cancel = Theme.KeyHint(Make.Button("Cancel", Close), "Esc");
            CancelButton = (IButtonControl)cancel;
            Controls.Add(Make.Fill(Lines));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Item code, barcode or name", Item, 220), Make.Field("Quantity (units)", Qty, 120),
                Theme.KeyHint(Make.Button("Add", () => Run(Add)), "Enter"), Theme.KeyHint(Make.Button("Remove", Remove), "Del")));
            Controls.Add(Make.Row(DockStyle.Top, Make.Field("Supplier", Supplier)));
            Controls.Add(Make.Row(DockStyle.Bottom, Make.Field("Note for the supplier", Note, 320), save, cancel));
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.F5) { e.Handled = true; Run(Save); }
                else if (e.KeyCode == Keys.Delete && Lines.Focused) { e.Handled = true; Remove(); }
            };
            Shown += (s, e) => Run(LoadSuppliers);
            Fill();
        }

        private async void Run(Func<Task> action)
        {
            if (_busy) return;
            _busy = true;
            try { await action(); }
            catch (ApiException ex) { Ui.Error(ex.Message); }
            catch (Exception ex) { Program.Report(ex); }
            finally { _busy = false; }
        }

        internal async Task LoadSuppliers()
        {
            if (_order != null || Supplier.Items.Count > 0) return;
            var r = await _api.Get<SupplierList>("suppliers");
            foreach (var s in r.Suppliers) Supplier.Items.Add(s);
        }

        private class SupplierList { public List<NamedId> Suppliers = new List<NamedId>(); }

        internal async Task Add()
        {
            string q = Item.Text.Trim();
            if (q.Length == 0) return;
            if (!int.TryParse(Qty.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int qty) || qty < 1 || qty > 1_000_000)
            {
                Ui.Error("Enter the quantity in units.");
                Qty.Focus();
                return;
            }
            // the search puts an exact code first, then a barcode, so two results are enough
            var found = await _api.Get<ItemSearchResponse>("items/search?limit=2&q=" + Uri.EscapeDataString(q));
            var item = found.Items.FirstOrDefault(i => string.Equals(i.Code, q, StringComparison.OrdinalIgnoreCase))
                       ?? found.Items.FirstOrDefault(i => i.Id == found.BarcodeItemId) ?? (found.Total == 1 ? found.Items[0] : null);
            if (item == null) { Ui.Error("No single match. Scan the barcode or type the exact code."); return; }
            var line = _lines.FirstOrDefault(l => l.ItemId == item.Id);
            if (line == null) _lines.Add(new Line { ItemId = item.Id, Qty = qty, Code = item.Code, Name = item.Name });
            else line.Qty = qty;       // typed again: the new figure replaces the old
            Item.Clear();
            Qty.Clear();
            Item.Focus();
            Fill();
        }

        private void Remove()
        {
            var line = Lines.Selected<Line>();
            if (line == null) return;
            _lines.Remove(line);
            Fill();
        }

        private void Fill()
        {
            Lines.Items.Clear();
            foreach (var l in _lines) Lines.Add(l, l.Code, l.Name, l.Qty);
            Theme.ApplySort(Lines);
        }

        internal async Task Save()
        {
            var supplier = Supplier.SelectedItem as NamedId;
            if (supplier == null || _lines.Count == 0) { Ui.Error("Choose a supplier and add at least one item."); return; }
            var body = new PurchaseOrderRequest
            {
                SupplierId = supplier.Id, Note = Note.Text.Trim(),
                Lines = _lines.Select(l => new PurchaseOrderRequestLine { ItemId = l.ItemId, Qty = l.Qty }).ToList()
            };
            Saved = _order == null
                ? await _api.Post<PurchaseOrderDto>("purchase-orders", body)
                : await _api.Put<PurchaseOrderDto>("purchase-orders/" + _order.Id, body);
            Close();
        }
    }

    /// <summary>The order on A4, to the printer or a PDF file.</summary>
    internal static class PurchaseOrderPrint
    {
        /// <summary>False when the user closes the printer choice. Tests replace it.</summary>
        internal static Func<string, Document, bool> Print = ToPrinter;

        internal static Document Build(PurchaseOrderDto order, ShopDto shop)
        {
            var doc = new Document();
            doc.Info.Title = order.PoNo;
            var normal = doc.Styles[StyleNames.Normal];
            normal.Font.Name = "Segoe UI";
            normal.Font.Size = 9;
            var section = doc.AddSection();
            section.PageSetup = doc.DefaultPageSetup.Clone();
            section.PageSetup.PageFormat = PageFormat.A4;
            section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromMillimeter(15);
            section.PageSetup.TopMargin = section.PageSetup.BottomMargin = Unit.FromMillimeter(15);

            void Line(string text, double size = 9, bool bold = false, double after = 0)
            {
                if (string.IsNullOrEmpty(text)) return;
                var p = section.AddParagraph(text);
                p.Format.Font.Size = size;
                p.Format.Font.Bold = bold;
                p.Format.SpaceAfter = after;
            }
            Line(shop.Name, 14, true);
            Line(shop.Address);
            Line(string.IsNullOrEmpty(shop.Phone) ? null : "TP: " + shop.Phone);
            Line(shop.Email);
            Line("PURCHASE ORDER " + order.PoNo + (order.Status == "cancelled" ? " - CANCELLED" : ""), 13, true, 4);
            Line("Date: " + Fmt.Time(order.CreatedAt).Split(' ')[0]);
            Line("To: " + order.Supplier, 10, true, 6);

            var table = section.AddTable();
            table.Borders.Width = 0.5;
            foreach (var (width, right) in new[] { (22.0, false), (68.0, false), (20.0, true), (26.0, true), (20.0, true), (24.0, true) })
                table.AddColumn(Unit.FromMillimeter(width)).Format.Alignment = right ? ParagraphAlignment.Right : ParagraphAlignment.Left;
            void Row(bool bold, params string[] cells)
            {
                var row = table.AddRow();
                row.Format.Font.Bold = bold;
                row.HeadingFormat = bold && table.Rows.Count == 1;
                for (int i = 0; i < cells.Length; i++) row.Cells[i].AddParagraph(cells[i] ?? "");
            }
            Row(true, "Code", "Item", "Quantity", "Packs", "Est. cost", "Est. amount");
            foreach (var l in order.Lines)
                Row(false, l.Code, l.Name, l.Qty.ToString(CultureInfo.InvariantCulture), PurchaseOrderView.Packs(l.Qty, l.PackSize),
                    Money.Format(l.UnitCostCents), Money.Format(l.AmountCents));
            Row(true, "", "Estimated total Rs", "", "", "", Money.Format(order.TotalCents));

            var foot = section.AddParagraph("Prices are our last cost, an estimate only. Your invoice prices apply.");
            foot.Format.SpaceBefore = 8;
            foot.Format.Font.Italic = true;
            Line(order.Note, after: 6);
            Line("Ordered by: " + order.CreatedBy + "        Signature: ______________________", after: 0);
            return doc;
        }

        internal static bool Save(Document doc, string path)
        {
            try
            {
                var renderer = new PdfDocumentRenderer(true) { Document = doc };
                renderer.RenderDocument();
                renderer.PdfDocument.Save(path);
                return true;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                Ui.Error("Could not save the file: " + ex.Message);
                return false;
            }
        }

        /// <summary>One A4 page on any surface; the printer, or a bitmap in a test.</summary>
        internal static void DrawPage(System.Drawing.Graphics g, DocumentRenderer renderer, int page)
        {
            g.PageUnit = GraphicsUnit.Point;
            using (var surface = XGraphics.FromGraphics(g, new XSize(Unit.FromMillimeter(210).Point, Unit.FromMillimeter(297).Point)))
                renderer.RenderPage(surface, page);
        }

        private static bool ToPrinter(string title, Document doc)
        {
            var renderer = new DocumentRenderer(doc);
            renderer.PrepareDocument();
            try
            {
                int page = 0;
                using (var print = new System.Drawing.Printing.PrintDocument { DocumentName = title })
                using (var dialog = new PrintDialog { Document = print, UseEXDialog = true })
                {
                    var a4 = print.PrinterSettings.PaperSizes.Cast<System.Drawing.Printing.PaperSize>()
                                  .FirstOrDefault(p => p.Kind == System.Drawing.Printing.PaperKind.A4);
                    if (a4 != null) print.DefaultPageSettings.PaperSize = a4;
                    if (dialog.ShowDialog() != DialogResult.OK) return false;
                    print.BeginPrint += (s, e) => page = 0;
                    print.PrintPage += (s, e) =>
                    {
                        DrawPage(e.Graphics, renderer, ++page);
                        e.HasMorePages = page < renderer.FormattedDocument.PageCount;
                    };
                    return Printing.Send(print);
                }
            }
            catch (Exception ex)     // whatever went wrong, it must not pass for a printed order
            {
                Ui.Error("Could not print: " + ex.Message);
                return false;
            }
        }
    }
}
