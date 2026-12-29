using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace Madara.Client
{
    /// <summary>
    /// Worker/Assistant/Preparer/Owner screen: search items, build a slip, print slip barcode.
    /// </summary>
    public class WorkerForm : Form
    {
        // ── search panel ──
        private TextBox    _txtSearch;
        private ListView   _lvItems;
        private NumericUpDown _nudQty;
        private Button     _btnAdd;

        // ── slip panel ──
        private ListView   _lvSlip;
        private Label      _lblTotal;
        private Button     _btnConfirm, _btnClear;

        // ── status ──
        private StatusStrip _status;
        private ToolStripStatusLabel _lblStatus;

        // ── debounce ──
        private System.Windows.Forms.Timer _debounce;
        private List<JToken> _searchResults = new List<JToken>();
        private List<SlipLine> _lines = new List<SlipLine>();

        // ── health ──
        private System.Windows.Forms.Timer _healthTimer;
        private bool _serviceOnline = true;

        public WorkerForm()
        {
            Text        = $"Madara POS — Slip Entry ({ApiClient.DisplayName})";
            ClientSize  = new Size(900, 580);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview  = true;

            BuildUi();
            WireEvents();
            StartHealthCheck();
        }

        private void BuildUi()
        {
            // ── left panel: search ───────────────────────────────────────────
            var pnlLeft = new Panel { Location = new Point(0,0), Size = new Size(440, ClientSize.Height - 30), BorderStyle = BorderStyle.FixedSingle };

            var lblSearch = new Label { Text = "Search (code / barcode / name):", Location = new Point(6,6), AutoSize = true };
            _txtSearch = new TextBox { Location = new Point(6,26), Size = new Size(422,22), TabIndex = 0 };

            _lvItems = new ListView { Location = new Point(6,52), Size = new Size(422, 380),
                View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
            _lvItems.Columns.Add("Code",    70);
            _lvItems.Columns.Add("Name",   200);
            _lvItems.Columns.Add("Price",   70);
            _lvItems.Columns.Add("Stock",   50);

            var lblQty = new Label { Text = "Qty:", Location = new Point(6, 440), AutoSize = true };
            _nudQty = new NumericUpDown { Location = new Point(40,436), Size = new Size(60,24), Minimum=1, Maximum=9999, Value=1 };
            _btnAdd = new Button { Text = "Add [F2]", Location = new Point(110,435), Size = new Size(100,26),
                BackColor = Color.ForestGreen, ForeColor = Color.White };

            pnlLeft.Controls.AddRange(new Control[] { lblSearch, _txtSearch, _lvItems, lblQty, _nudQty, _btnAdd });

            // ── right panel: slip ────────────────────────────────────────────
            var pnlRight = new Panel { Location = new Point(444,0), Size = new Size(ClientSize.Width-444, ClientSize.Height-30) };

            var lblSlip = new Label { Text = "Current Slip:", Location = new Point(6,6), AutoSize = true };
            _lvSlip = new ListView { Location = new Point(6,26), Size = new Size(pnlRight.Width-12, 380),
                View = View.Details, FullRowSelect = true, MultiSelect = false };
            _lvSlip.Columns.Add("Name",   200);
            _lvSlip.Columns.Add("Qty",     40);
            _lvSlip.Columns.Add("Unit",    70);
            _lvSlip.Columns.Add("Amount",  70);

            _lblTotal = new Label { Text = "Total: Rs 0.00", Location = new Point(6,412),
                Font = new Font("Segoe UI", 11, FontStyle.Bold), AutoSize = true };

            _btnConfirm = new Button { Text = "Confirm Slip [F5]", Location = new Point(6, 440),
                Size = new Size(160, 30), BackColor = Color.SteelBlue, ForeColor = Color.White };
            _btnClear   = new Button { Text = "Clear [Esc]",        Location = new Point(176, 440),
                Size = new Size(90, 30) };

            pnlRight.Controls.AddRange(new Control[] { lblSlip, _lvSlip, _lblTotal, _btnConfirm, _btnClear });

            // ── status strip ──────────────────────────────────────────────────
            _status = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("Ready");
            _status.Items.Add(_lblStatus);

            Controls.Add(pnlLeft);
            Controls.Add(pnlRight);
            Controls.Add(_status);
        }

        private void WireEvents()
        {
            _debounce = new System.Windows.Forms.Timer { Interval = 200 };
            _debounce.Tick += async (s,e) => { _debounce.Stop(); await DoSearch(_txtSearch.Text.Trim()); };
            _txtSearch.TextChanged += (s,e) => { _debounce.Stop(); _debounce.Start(); };

            _btnAdd.Click += (s,e) => AddToSlip();
            _lvItems.DoubleClick += (s,e) => AddToSlip();

            _btnConfirm.Click += async (s,e) => await ConfirmSlip();
            _btnClear.Click   += (s,e) => ClearSlip();

            KeyDown += (s,e) => {
                if (e.KeyCode == Keys.F2) { AddToSlip(); e.Handled = true; }
                if (e.KeyCode == Keys.F5) { _btnConfirm.PerformClick(); e.Handled = true; }
                if (e.KeyCode == Keys.Escape) { ClearSlip(); e.Handled = true; }
                if (e.KeyCode == Keys.Delete && _lvSlip.Focused) RemoveSelected();
            };

            _lvSlip.KeyDown += (s,e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
        }

        private void StartHealthCheck()
        {
            _healthTimer = new System.Windows.Forms.Timer { Interval = 10000 };
            _healthTimer.Tick += async (s,e) => {
                bool ok = await ApiClient.PingAsync();
                if (ok != _serviceOnline) {
                    _serviceOnline = ok;
                    _lblStatus.Text = ok ? "Service online" : "⚠ Service offline";
                    _lblStatus.ForeColor = ok ? Color.Black : Color.Red;
                }
            };
            _healthTimer.Start();
        }

        private async Task DoSearch(string q)
        {
            if (q.Length < 1) { _lvItems.Items.Clear(); _searchResults.Clear(); return; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var r = await ApiClient.GetAsync($"items/search?q={Uri.EscapeDataString(q)}&limit=50");
                _searchResults = r["items"]?.ToList() ?? new List<JToken>();
                _lvItems.Items.Clear();
                foreach (var item in _searchResults)
                {
                    var lvi = new ListViewItem(item["code"]?.ToString() ?? "");
                    lvi.SubItems.Add(item["name"]?.ToString() ?? "");
                    long price = item["selling_price_cents"]?.ToObject<long>() ?? 0;
                    lvi.SubItems.Add(FormatMoney(price));
                    int stock = item["on_hand_qty"]?.ToObject<int>() ?? 0;
                    lvi.SubItems.Add(stock.ToString());
                    if (stock == 0) lvi.ForeColor = Color.Gray;
                    lvi.Tag = item;
                    _lvItems.Items.Add(lvi);
                }
                _lblStatus.Text = $"Found {_searchResults.Count} items in {sw.ElapsedMilliseconds} ms";
            }
            catch (ApiException ax) when (ax.StatusCode == 401)
            {
                Close();
            }
            catch (Exception ex) { _lblStatus.Text = "Search error: " + ex.Message; }
        }

        private void AddToSlip()
        {
            if (_lvItems.SelectedItems.Count == 0) return;
            var item = (JToken)_lvItems.SelectedItems[0].Tag;
            int  qty   = (int)_nudQty.Value;
            int  stock = item["on_hand_qty"]?.ToObject<int>() ?? 0;
            if (stock == 0) { MessageBox.Show("No stock available for this item.", "Stock"); return; }

            int batchId = GetBestBatch(item["id"]?.ToObject<int>() ?? 0).GetAwaiter().GetResult();
            if (batchId == 0) { MessageBox.Show("No available batch.", "Batch"); return; }

            long unitPrice = item["selling_price_cents"]?.ToObject<long>() ?? 0;
            var  line      = new SlipLine
            {
                ItemId       = item["id"]?.ToObject<int>() ?? 0,
                BatchId      = batchId,
                Name         = item["name"]?.ToString() ?? "",
                Qty          = qty,
                UnitPriceCents = unitPrice
            };
            _lines.Add(line);
            RefreshSlipList();
            _nudQty.Value = 1;
        }

        private async Task<int> GetBestBatch(int itemId)
        {
            try
            {
                var r = await ApiClient.GetAsync($"items/{itemId}/batches");
                var batches = r["batches"] as JArray;
                if (batches == null || batches.Count == 0) return 0;
                foreach (JObject b in batches)
                {
                    int avail = b["available_qty"]?.ToObject<int>() ?? 0;
                    if (avail > 0) return b["id"]?.ToObject<int>() ?? 0;
                }
                return 0;
            }
            catch { return 0; }
        }

        private void RefreshSlipList()
        {
            _lvSlip.Items.Clear();
            long total = 0;
            foreach (var l in _lines)
            {
                long amount = l.UnitPriceCents * l.Qty;
                total += amount;
                var lvi = new ListViewItem(l.Name);
                lvi.SubItems.Add(l.Qty.ToString());
                lvi.SubItems.Add(FormatMoney(l.UnitPriceCents));
                lvi.SubItems.Add(FormatMoney(amount));
                lvi.Tag = l;
                _lvSlip.Items.Add(lvi);
            }
            _lblTotal.Text = $"Total: Rs {total / 100.0:F2}";
        }

        private void RemoveSelected()
        {
            if (_lvSlip.SelectedItems.Count == 0) return;
            var line = (SlipLine)_lvSlip.SelectedItems[0].Tag;
            _lines.Remove(line);
            RefreshSlipList();
        }

        private async Task ConfirmSlip()
        {
            if (_lines.Count == 0) { MessageBox.Show("Add items first.", "Slip"); return; }
            _btnConfirm.Enabled = false;
            _lblStatus.Text = "Creating slip…";
            try
            {
                var lineReqs = _lines.Select(l => new {
                    item_id        = l.ItemId,
                    batch_id       = l.BatchId,
                    qty            = l.Qty,
                    unit_price_cents = l.UnitPriceCents
                }).ToList();

                var r     = await ApiClient.PostAsync("slips", new { lines = lineReqs });
                string no = r["slip_no"]?.ToString();
                string exp = r["expires_at"]?.ToString();

                MessageBox.Show($"Slip {no} created.\nExpires: {exp}\n\nPrint the slip and hand to cashier.",
                    "Slip Created", MessageBoxButtons.OK, MessageBoxIcon.Information);
                ClearSlip();
                _lblStatus.Text = $"Slip {no} confirmed.";
            }
            catch (ApiException ax)
            {
                string msg = ax.StatusCode == 409 ? "Stock conflict — please re-check quantities."
                           : ax.StatusCode == 422 ? "Business rule error: " + ax.Message
                           : "Error: " + ax.Message;
                MessageBox.Show(msg, "Slip Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                if (ax.StatusCode == 409) { ClearSlip(); _txtSearch.Focus(); }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Error"); }
            finally { _btnConfirm.Enabled = true; }
        }

        private void ClearSlip()
        {
            _lines.Clear();
            RefreshSlipList();
        }

        private static string FormatMoney(long cents) => $"Rs {cents / 100.0:F2}";

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _healthTimer?.Stop();
            base.OnFormClosed(e);
        }
    }

    internal class SlipLine
    {
        public int    ItemId;
        public int    BatchId;
        public string Name;
        public int    Qty;
        public long   UnitPriceCents;
    }
}
