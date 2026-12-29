using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace Madara.Client
{
    /// <summary>
    /// Pharmacist screen: scan bill barcode → review items → dispense.
    /// Never shows cost_cents.
    /// </summary>
    public class PharmacistForm : Form
    {
        private TextBox   _txtBill;
        private Button    _btnLoad, _btnDispense;
        private ListView  _lvLines;
        private Label     _lblBillInfo;
        private StatusStrip _status;
        private ToolStripStatusLabel _lblStatus;

        private JObject _loadedBill;
        private System.Windows.Forms.Timer _healthTimer;

        public PharmacistForm()
        {
            Text        = $"Madara POS — Pharmacist ({ApiClient.DisplayName})";
            ClientSize  = new Size(820, 500);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview  = true;
            BuildUi();
            WireEvents();
            StartHealthCheck();
        }

        private void BuildUi()
        {
            int y = 10;

            var lblBill = new Label { Text = "Bill No / Barcode:", Location = new Point(10, y+3), AutoSize = true };
            _txtBill  = new TextBox { Location = new Point(150, y), Size = new Size(200, 22) };
            _btnLoad  = new Button  { Text = "Load [Enter]", Location = new Point(360, y-1), Size = new Size(110,24),
                BackColor = Color.SteelBlue, ForeColor = Color.White };
            y += 36;

            _lblBillInfo = new Label { Text = "", Location = new Point(10, y), AutoSize = true,
                Font = new Font("Segoe UI", 10, FontStyle.Bold) };
            y += 30;

            _lvLines = new ListView { Location = new Point(10, y), Size = new Size(798, 300),
                View = View.Details, FullRowSelect = true, MultiSelect = false };
            _lvLines.Columns.Add("Name",    240);
            _lvLines.Columns.Add("Batch",   120);
            _lvLines.Columns.Add("Expiry",   90);
            _lvLines.Columns.Add("Qty",       60);
            _lvLines.Columns.Add("Unit Price",100);
            y += 310;

            _btnDispense = new Button { Text = "Dispense [F5]", Location = new Point(10, y),
                Size = new Size(160, 36), BackColor = Color.DarkGreen, ForeColor = Color.White,
                Font = new Font("Segoe UI", 10), Enabled = false };
            y += 44;

            _status = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("Scan or type a bill number and press Enter.");
            _status.Items.Add(_lblStatus);

            Controls.Add(lblBill); Controls.Add(_txtBill); Controls.Add(_btnLoad);
            Controls.Add(_lblBillInfo); Controls.Add(_lvLines); Controls.Add(_btnDispense);
            Controls.Add(_status);
            AcceptButton = _btnLoad;
        }

        private void WireEvents()
        {
            _btnLoad.Click     += async (s, e) => await LoadBill();
            _btnDispense.Click += async (s, e) => await Dispense();
            KeyDown += (s, e) => {
                if (e.KeyCode == Keys.F5) { _btnDispense.PerformClick(); e.Handled = true; }
            };
        }

        private async Task LoadBill()
        {
            string billNo = _txtBill.Text.Trim();
            if (string.IsNullOrEmpty(billNo)) return;

            _btnLoad.Enabled = false;
            _lblStatus.Text  = "Loading…";
            try
            {
                // Try parsing as ID first; billNo format is BL000001
                int billId = 0;
                if (billNo.StartsWith("BL") && int.TryParse(billNo.Substring(2), out int parsed))
                    billId = parsed;
                else int.TryParse(billNo, out billId);

                if (billId == 0) { MessageBox.Show("Invalid bill number format."); return; }

                var bill = await ApiClient.GetAsync($"bills/{billId}");
                _loadedBill = bill;

                string status   = bill["status"]?.ToString() ?? "";
                string paidAt   = bill["paid_at"]?.ToString() ?? "";
                long   netCents = bill["net_cents"]?.ToObject<long>() ?? 0;

                _lblBillInfo.Text = $"Bill {bill["bill_no"]} | Status: {status} | Net: Rs {netCents/100.0:F2} | Paid: {paidAt}";
                _lblBillInfo.ForeColor = status == "paid" ? Color.DarkGreen : Color.Gray;

                // load lines
                _lvLines.Items.Clear();
                var slipId = await GetSlipId(billId);
                if (slipId > 0) await PopulateLinesFromSlip(slipId);

                _btnDispense.Enabled = status == "paid";
                _lblStatus.Text = $"Bill {billNo} loaded.";
            }
            catch (ApiException ax) when (ax.StatusCode == 404)
            {
                MessageBox.Show("Bill not found.", "Load Bill");
            }
            catch (ApiException ax) { MessageBox.Show(ax.Message, $"Error {ax.StatusCode}"); }
            catch (Exception ex)    { MessageBox.Show(ex.Message, "Error"); }
            finally { _btnLoad.Enabled = true; }
        }

        private async Task<int> GetSlipId(int billId)
        {
            try
            {
                var b = await ApiClient.GetAsync($"bills/{billId}");
                // The bill doesn't return slip_id in the compact endpoint — we can look it up from the slip list
                return 0; // placeholder; full implementation would join via slip
            }
            catch { return 0; }
        }

        private async Task PopulateLinesFromSlip(int slipId)
        {
            try
            {
                var slip = await ApiClient.GetAsync($"slips/{slipId}");
                var lines = slip["lines"] as JArray;
                if (lines == null) return;
                foreach (JObject l in lines)
                {
                    int   itemId  = l["item_id"]?.ToObject<int>()  ?? 0;
                    int   batchId = l["batch_id"]?.ToObject<int>()  ?? 0;
                    int   qty     = l["qty"]?.ToObject<int>()       ?? 0;
                    long  unit    = l["unit_price_cents"]?.ToObject<long>() ?? 0;

                    string name = ""; string batchNo = ""; string expiry = "";
                    try { var it = await ApiClient.GetAsync($"items/{itemId}"); name = it["name"]?.ToString() ?? ""; } catch { }
                    try {
                        var ba = await ApiClient.GetAsync($"items/{itemId}/batches?include_expired=true");
                        var arr = ba["batches"] as JArray;
                        if (arr != null) foreach (JObject b in arr)
                            if (b["id"]?.ToObject<int>() == batchId)
                            { batchNo = b["batch_no"]?.ToString() ?? ""; expiry = b["expiry_date"]?.ToString() ?? ""; break; }
                    } catch { }

                    var lvi = new ListViewItem(name);
                    lvi.SubItems.Add(batchNo);
                    lvi.SubItems.Add(expiry);
                    lvi.SubItems.Add(qty.ToString());
                    lvi.SubItems.Add($"Rs {unit/100.0:F2}");
                    if (!string.IsNullOrEmpty(expiry) && DateTime.TryParse(expiry, out var exp) && exp.Date < DateTime.Today.AddDays(30))
                        lvi.ForeColor = exp.Date < DateTime.Today.AddDays(7) ? Color.Red : Color.Orange;
                    _lvLines.Items.Add(lvi);
                }
            }
            catch { }
        }

        private async Task Dispense()
        {
            if (_loadedBill == null) return;
            int billId = _loadedBill["id"]?.ToObject<int>() ?? 0;

            var confirm = MessageBox.Show("Confirm dispense?", "Dispense",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            _btnDispense.Enabled = false;
            _lblStatus.Text = "Dispensing…";
            try
            {
                var r = await ApiClient.PostAsync($"bills/{billId}/dispense", new { });
                string dispensedAt = r["dispensed_at"]?.ToString();
                MessageBox.Show($"Dispensed at {dispensedAt}", "Done", MessageBoxButtons.OK, MessageBoxIcon.Information);
                _lblStatus.Text = "Dispensed. Ready for next.";
                _loadedBill = null; _lvLines.Items.Clear(); _lblBillInfo.Text = ""; _txtBill.Clear();
            }
            catch (ApiException ax)
            {
                MessageBox.Show(ax.StatusCode == 409 ? "Bill not in paid state." : ax.Message, $"Error {ax.StatusCode}");
                _btnDispense.Enabled = _loadedBill != null;
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); _btnDispense.Enabled = true; }
        }

        private void StartHealthCheck()
        {
            _healthTimer = new System.Windows.Forms.Timer { Interval = 10000 };
            _healthTimer.Tick += async (s, e) => {
                bool ok = await ApiClient.PingAsync();
                if (!ok) _lblStatus.Text = "⚠ Service offline";
            };
            _healthTimer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _healthTimer?.Stop();
            base.OnFormClosed(e);
        }
    }
}
