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
    /// Cashier screen: scan slip barcode → see lines → apply discount → take payment → save bill.
    /// </summary>
    public class CashierForm : Form
    {
        private TextBox   _txtSlip;
        private Button    _btnLoad;
        private ListView  _lvLines;
        private Label     _lblGross, _lblDiscount, _lblNet;
        private ComboBox  _cboDiscType;
        private NumericUpDown _nudDiscValue;
        private TextBox   _txtDiscReason;
        private GroupBox  _grpPayment;
        private NumericUpDown _nudCash, _nudCard;
        private Label     _lblChange;
        private Button    _btnPay;
        private StatusStrip _status;
        private ToolStripStatusLabel _lblStatus;

        private JObject _loadedSlip;
        private long    _netCents;

        private System.Windows.Forms.Timer _healthTimer;

        public CashierForm()
        {
            Text        = $"Madara POS — Cashier ({ApiClient.DisplayName})";
            ClientSize  = new Size(820, 600);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview  = true;
            BuildUi();
            WireEvents();
            StartHealthCheck();
        }

        private void BuildUi()
        {
            int y = 10;

            var lblSlip = new Label { Text = "Slip No / Barcode:", Location = new Point(10, y+3), AutoSize = true };
            _txtSlip  = new TextBox { Location = new Point(150, y), Size = new Size(200, 22), TabIndex = 0 };
            _btnLoad  = new Button  { Text = "Load [Enter]", Location = new Point(360, y-1), Size = new Size(110, 24),
                BackColor = Color.SteelBlue, ForeColor = Color.White };
            y += 36;

            _lvLines = new ListView { Location = new Point(10, y), Size = new Size(798, 220),
                View = View.Details, FullRowSelect = true, MultiSelect = false };
            _lvLines.Columns.Add("Name",   240);
            _lvLines.Columns.Add("Batch",  100);
            _lvLines.Columns.Add("Expiry",  80);
            _lvLines.Columns.Add("Qty",     50);
            _lvLines.Columns.Add("Unit",    80);
            _lvLines.Columns.Add("Amount",  80);
            y += 230;

            _lblGross = new Label { Text = "Gross: Rs 0.00", Location = new Point(10, y), AutoSize = true, Font = new Font("Segoe UI", 10) };
            y += 24;

            var lblDT = new Label { Text = "Discount:", Location = new Point(10, y+3), AutoSize = true };
            _cboDiscType = new ComboBox { Location = new Point(90, y), Size = new Size(90, 22), DropDownStyle = ComboBoxStyle.DropDownList };
            _cboDiscType.Items.AddRange(new[] { "none", "percent", "fixed" });
            _cboDiscType.SelectedIndex = 0;
            _nudDiscValue = new NumericUpDown { Location = new Point(190, y), Size = new Size(90, 22), Minimum=0, Maximum=100000, Value=0 };
            var lblReason = new Label { Text = "Reason:", Location = new Point(290, y+3), AutoSize = true };
            _txtDiscReason = new TextBox { Location = new Point(345, y), Size = new Size(200, 22) };
            y += 30;

            _lblDiscount = new Label { Text = "Discount: Rs 0.00", Location = new Point(10, y), AutoSize = true };
            _lblNet      = new Label { Text = "NET: Rs 0.00", Location = new Point(200, y),
                Font = new Font("Segoe UI", 11, FontStyle.Bold), AutoSize = true };
            y += 36;

            _grpPayment = new GroupBox { Text = "Payment", Location = new Point(10, y), Size = new Size(798, 120) };
            var lblCash = new Label { Text = "Cash:", Location = new Point(10, 25), AutoSize = true };
            _nudCash = new NumericUpDown { Location = new Point(80, 22), Size = new Size(120, 22), Maximum=10000000, DecimalPlaces=0 };
            var lblCard = new Label { Text = "Card:", Location = new Point(220, 25), AutoSize = true };
            _nudCard = new NumericUpDown { Location = new Point(270, 22), Size = new Size(120, 22), Maximum=10000000, DecimalPlaces=0 };
            _lblChange = new Label { Text = "Change: Rs 0.00", Location = new Point(10, 56),
                Font = new Font("Segoe UI", 10, FontStyle.Bold), AutoSize = true };
            _btnPay = new Button { Text = "Save Bill [F5]", Location = new Point(600, 22), Size = new Size(140, 36),
                BackColor = Color.DarkGreen, ForeColor = Color.White, Font = new Font("Segoe UI", 10), Enabled = false };
            _grpPayment.Controls.AddRange(new Control[] { lblCash, _nudCash, lblCard, _nudCard, _lblChange, _btnPay });
            y += 130;

            _status = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("Scan or type a slip number and press Enter.");
            _status.Items.Add(_lblStatus);

            Controls.Add(lblSlip); Controls.Add(_txtSlip); Controls.Add(_btnLoad);
            Controls.Add(_lvLines); Controls.Add(_lblGross);
            Controls.Add(lblDT); Controls.Add(_cboDiscType); Controls.Add(_nudDiscValue);
            Controls.Add(lblReason); Controls.Add(_txtDiscReason);
            Controls.Add(_lblDiscount); Controls.Add(_lblNet);
            Controls.Add(_grpPayment);
            Controls.Add(_status);
            AcceptButton = _btnLoad;
        }

        private void WireEvents()
        {
            _btnLoad.Click += async (s, e) => await LoadSlip();
            _nudDiscValue.ValueChanged += (s, e) => RecalcTotals();
            _cboDiscType.SelectedIndexChanged += (s, e) => RecalcTotals();
            _nudCash.ValueChanged += (s, e) => RecalcChange();
            _nudCard.ValueChanged += (s, e) => RecalcChange();
            _btnPay.Click += async (s, e) => await SaveBill();

            KeyDown += (s, e) => {
                if (e.KeyCode == Keys.F5) { _btnPay.PerformClick(); e.Handled = true; }
                if (e.KeyCode == Keys.F4) { _btnLoad.PerformClick(); e.Handled = true; }
            };
        }

        private async Task LoadSlip()
        {
            string slipNo = _txtSlip.Text.Trim();
            if (string.IsNullOrEmpty(slipNo)) return;

            _btnLoad.Enabled = false;
            _lblStatus.Text  = "Loading…";
            try
            {
                // search by slip_no — query the list endpoint
                var list = await ApiClient.GetAsync($"slips?status=open");
                var slips = list["slips"] as JArray;

                JObject slip = null;
                if (slips != null)
                    foreach (JObject s in slips)
                        if (s["slip_no"]?.ToString() == slipNo || s["id"]?.ToString() == slipNo)
                        { slip = s; break; }

                if (slip == null) { MessageBox.Show("Slip not found or not open.", "Load Slip"); return; }

                int slipId = slip["id"]?.ToObject<int>() ?? 0;
                var detail = await ApiClient.GetAsync($"slips/{slipId}");

                _loadedSlip = detail;
                await PopulateLines(detail);
                _txtSlip.Text = slipNo;
                _lblStatus.Text = $"Slip {slipNo} loaded.";
                _btnPay.Enabled = true;
            }
            catch (ApiException ax) { MessageBox.Show(ax.Message, $"Error {ax.StatusCode}"); }
            catch (Exception ex)    { MessageBox.Show(ex.Message, "Error"); }
            finally { _btnLoad.Enabled = true; }
        }

        private async Task PopulateLines(JObject slip)
        {
            _lvLines.Items.Clear();
            long gross = 0;
            var lines = slip["lines"] as JArray;
            if (lines == null) return;

            foreach (JObject l in lines)
            {
                int    batchId = l["batch_id"]?.ToObject<int>() ?? 0;
                int    itemId  = l["item_id"]?.ToObject<int>()  ?? 0;
                int    qty     = l["qty"]?.ToObject<int>()       ?? 0;
                long   unit    = l["unit_price_cents"]?.ToObject<long>() ?? 0;
                long   amount  = unit * qty;
                gross += amount;

                string batchNo = ""; string expiry = "";
                try
                {
                    var batches = await ApiClient.GetAsync($"items/{itemId}/batches?include_expired=true");
                    var ba = batches["batches"] as JArray;
                    if (ba != null) foreach (JObject b in ba)
                        if (b["id"]?.ToObject<int>() == batchId)
                        { batchNo = b["batch_no"]?.ToString() ?? ""; expiry = b["expiry_date"]?.ToString() ?? ""; break; }
                }
                catch { }

                // get item name
                string name = "";
                try { var it = await ApiClient.GetAsync($"items/{itemId}"); name = it["name"]?.ToString() ?? ""; } catch { }

                var lvi = new ListViewItem(name);
                lvi.SubItems.Add(batchNo);
                lvi.SubItems.Add(expiry);
                lvi.SubItems.Add(qty.ToString());
                lvi.SubItems.Add(FormatMoney(unit));
                lvi.SubItems.Add(FormatMoney(amount));
                _lvLines.Items.Add(lvi);
            }

            _lblGross.Text = $"Gross: Rs {gross / 100.0:F2}";
            _nudCash.Value = gross / 100;
            RecalcTotals();
        }

        private void RecalcTotals()
        {
            long gross = ParseMoneyLabel(_lblGross.Text);
            long disc  = 0;
            if (_cboDiscType.SelectedIndex == 1)       // percent (basis points * value%)
                disc = gross * (long)_nudDiscValue.Value / 100;
            else if (_cboDiscType.SelectedIndex == 2)  // fixed cents
                disc = (long)_nudDiscValue.Value * 100;
            disc = Math.Min(disc, gross);

            _netCents = gross - disc;
            _lblDiscount.Text = $"Discount: Rs {disc / 100.0:F2}";
            _lblNet.Text      = $"NET: Rs {_netCents / 100.0:F2}";
            RecalcChange();
        }

        private void RecalcChange()
        {
            long cash = (long)_nudCash.Value * 100;
            long card = (long)_nudCard.Value * 100;
            long paid = cash + card;
            long change = cash > 0 && card == 0 ? Math.Max(0, paid - _netCents) : 0;
            _lblChange.Text = $"Change: Rs {change / 100.0:F2}";
            _lblChange.ForeColor = change > 0 ? Color.DarkGreen : Color.Black;
        }

        private async Task SaveBill()
        {
            if (_loadedSlip == null) { MessageBox.Show("Load a slip first."); return; }
            int slipId = _loadedSlip["id"]?.ToObject<int>() ?? 0;

            var payments = new List<object>();
            long cashCents = (long)_nudCash.Value * 100;
            long cardCents = (long)_nudCard.Value * 100;
            if (cashCents > 0) payments.Add(new { method = "cash", amount_cents = cashCents });
            if (cardCents > 0) payments.Add(new { method = "card", amount_cents = cardCents });
            if (payments.Count == 0) { MessageBox.Show("Enter payment amount."); return; }

            int    discType  = _cboDiscType.SelectedIndex;
            string discTypeStr = discType == 1 ? "percent" : discType == 2 ? "fixed" : null;
            int    discVal     = (int)_nudDiscValue.Value * (discType == 1 ? 100 : 1); // pct → bps

            _btnPay.Enabled = false;
            _lblStatus.Text = "Saving bill…";
            try
            {
                var r = await ApiClient.PostAsync("bills", new {
                    slip_id        = slipId,
                    type           = "retail",
                    discount_type  = discTypeStr,
                    discount_value = discVal,
                    discount_reason = _txtDiscReason.Text.Trim(),
                    payments
                });

                long change  = r["change_cents"]?.ToObject<long>() ?? 0;
                string billNo = r["bill_no"]?.ToString();
                MessageBox.Show($"Bill {billNo} saved.\nChange: Rs {change / 100.0:F2}",
                    "Bill Paid", MessageBoxButtons.OK, MessageBoxIcon.Information);

                _loadedSlip = null; _lvLines.Items.Clear(); _lblGross.Text = "Gross: Rs 0.00";
                _lblDiscount.Text = "Discount: Rs 0.00"; _lblNet.Text = "NET: Rs 0.00";
                _nudCash.Value = 0; _nudCard.Value = 0; _txtSlip.Clear(); _btnPay.Enabled = false;
                _lblStatus.Text = $"Bill {billNo} saved. Ready.";
            }
            catch (ApiException ax)
            {
                MessageBox.Show(ax.StatusCode == 409 ? "Conflict — slip may have expired. Reload."
                              : ax.StatusCode == 422 ? "Payment insufficient or business rule error."
                              : ax.Message, $"Error {ax.StatusCode}");
                if (ax.StatusCode == 409) _btnPay.Enabled = false;
                else _btnPay.Enabled = true;
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); _btnPay.Enabled = true; }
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

        private static long ParseMoneyLabel(string text)
        {
            var parts = text.Split(' ');
            if (parts.Length < 3) return 0;
            if (double.TryParse(parts[2], out double v)) return (long)(v * 100);
            return 0;
        }

        private static string FormatMoney(long cents) => $"Rs {cents / 100.0:F2}";

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _healthTimer?.Stop();
            base.OnFormClosed(e);
        }
    }
}
