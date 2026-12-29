using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Http;
using System.Text;
using System.Windows.Forms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

public class MainForm : Form
{
    // ── controls ─────────────────────────────────────────────────────────────
    TextBox       _searchBox;
    ListView      _searchResults;
    NumericUpDown _qty;
    Button        _addBtn;

    ListView _billLines;
    Label    _totalLabel;
    Button   _saveBtn;
    Button   _clearBtn;

    StatusStrip          _status;
    ToolStripStatusLabel _statusLabel;

    // ── state ─────────────────────────────────────────────────────────────────
    readonly HttpClient _http =
        new HttpClient { BaseAddress = new Uri("http://localhost:5100/") };
    System.Windows.Forms.Timer _debounce;
    long _totalCents;

    struct BillLine
    {
        public long item_id, unit_cents;
        public string name;
        public int qty;
    }
    readonly List<BillLine> _lines = new List<BillLine>();

    // ── constructor ───────────────────────────────────────────────────────────
    public MainForm()
    {
        Text        = "Madara Pharmacy — Prototype";
        Size        = new Size(1100, 650);
        MinimumSize = new Size(900, 500);
        Font        = new Font("Segoe UI", 9f);

        BuildSearch();
        BuildBill();
        BuildStatus();
        BuildLayout();

        _debounce = new System.Windows.Forms.Timer { Interval = 200 };
        _debounce.Tick += async (s, e) =>
        {
            _debounce.Stop();
            await DoSearch(_searchBox.Text.Trim());
        };

        KeyPreview = true;
        KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.F5) { e.Handled = true; DoSaveBill(); }
        };
    }

    // ── build UI ──────────────────────────────────────────────────────────────

    void BuildSearch()
    {
        _searchBox = new TextBox
        {
            Dock = DockStyle.Top,
            Font = new Font("Segoe UI", 12f),
        };
        _searchBox.KeyUp += (s, e) => { _debounce.Stop(); _debounce.Start(); };

        _searchResults = new ListView
        {
            View          = View.Details,
            FullRowSelect = true,
            GridLines     = true,
            Dock          = DockStyle.Fill,
            HideSelection = false,
        };
        _searchResults.Columns.Add("Code",        70);
        _searchResults.Columns.Add("Name",        240);
        _searchResults.Columns.Add("Price (LKR)", 90, HorizontalAlignment.Right);
        _searchResults.Columns.Add("Stock",       60, HorizontalAlignment.Right);
        _searchResults.DoubleClick += (s, e) => DoAddToBill();

        _qty = new NumericUpDown
        {
            Minimum = 1, Maximum = 9999, Value = 1,
            Width = 70, Font = new Font("Segoe UI", 10f)
        };
        _addBtn = new Button { Text = "Add  [Enter]", AutoSize = true };
        _addBtn.Click += (s, e) => DoAddToBill();
    }

    void BuildBill()
    {
        _billLines = new ListView
        {
            View          = View.Details,
            FullRowSelect = true,
            GridLines     = true,
            Dock          = DockStyle.Fill,
            HideSelection = false,
        };
        _billLines.Columns.Add("Name",       220);
        _billLines.Columns.Add("Qty",         50, HorizontalAlignment.Right);
        _billLines.Columns.Add("Unit Price",  90, HorizontalAlignment.Right);
        _billLines.Columns.Add("Amount",      90, HorizontalAlignment.Right);

        _billLines.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Delete && _billLines.SelectedIndices.Count > 0)
            {
                int i = _billLines.SelectedIndices[0];
                _lines.RemoveAt(i);
                _billLines.Items.RemoveAt(i);
                RefreshTotal();
            }
        };

        _totalLabel = new Label
        {
            Text      = "Total: LKR 0.00",
            Font      = new Font("Segoe UI", 12f, FontStyle.Bold),
            Dock      = DockStyle.Bottom,
            Height    = 28,
            TextAlign = ContentAlignment.MiddleRight
        };

        _saveBtn = new Button
        {
            Text      = "Save Bill [F5]",
            Width     = 120, Height = 30,
            BackColor = Color.SteelBlue,
            ForeColor = Color.White
        };
        _clearBtn = new Button { Text = "Clear", Width = 80, Height = 30 };
        _saveBtn.Click  += (s, e) => DoSaveBill();
        _clearBtn.Click += (s, e) => DoClearBill();
    }

    void BuildStatus()
    {
        _status      = new StatusStrip();
        _statusLabel = new ToolStripStatusLabel("Ready — connecting to http://localhost:5100/");
        _status.Items.Add(_statusLabel);
    }

    void BuildLayout()
    {
        // Left: search area
        var qtyRow = new FlowLayoutPanel
        {
            Dock          = DockStyle.Top,
            AutoSize      = true,
            Padding       = new Padding(4),
            FlowDirection = FlowDirection.LeftToRight
        };
        qtyRow.Controls.Add(new Label { Text = "Qty:", AutoSize = true, Margin = new Padding(0, 7, 2, 0) });
        qtyRow.Controls.Add(_qty);
        qtyRow.Controls.Add(_addBtn);

        var leftPanel  = new Panel { Dock = DockStyle.Fill };
        var searchLbl  = new Label
        {
            Text = "Item Search  (↑↓ to navigate, Enter or double-click to add)",
            Dock = DockStyle.Top, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Height = 20
        };
        leftPanel.Controls.Add(_searchResults);
        leftPanel.Controls.Add(qtyRow);
        leftPanel.Controls.Add(_searchBox);
        leftPanel.Controls.Add(searchLbl);

        // Right: bill area
        var btnRow = new FlowLayoutPanel
        {
            Dock          = DockStyle.Bottom,
            AutoSize      = true,
            Padding       = new Padding(4),
            FlowDirection = FlowDirection.RightToLeft
        };
        btnRow.Controls.Add(_saveBtn);
        btnRow.Controls.Add(_clearBtn);

        var rightPanel = new Panel { Dock = DockStyle.Fill };
        var billLbl    = new Label
        {
            Text = "Current Bill  (Delete key removes selected line)",
            Dock = DockStyle.Top, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Height = 20
        };
        rightPanel.Controls.Add(_billLines);
        rightPanel.Controls.Add(btnRow);
        rightPanel.Controls.Add(_totalLabel);
        rightPanel.Controls.Add(billLbl);

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 500 };
        split.Panel1.Controls.Add(leftPanel);
        split.Panel2.Controls.Add(rightPanel);

        Controls.Add(split);
        Controls.Add(_status);
    }

    // ── actions ───────────────────────────────────────────────────────────────

    async System.Threading.Tasks.Task DoSearch(string q)
    {
        if (q.Length < 2) { _searchResults.Items.Clear(); return; }
        try
        {
            var sw   = System.Diagnostics.Stopwatch.StartNew();
            var json = await _http.GetStringAsync($"api/items?q={Uri.EscapeDataString(q)}");
            sw.Stop();

            var obj   = JObject.Parse(json);
            long svc  = obj["ms"].Value<long>();
            var items = obj["results"].ToObject<List<ItemRow>>();

            _searchResults.BeginUpdate();
            _searchResults.Items.Clear();
            foreach (var it in items)
            {
                var lvi = new ListViewItem(it.code);
                lvi.SubItems.Add(it.name);
                lvi.SubItems.Add((it.unit_cents / 100.0).ToString("N2"));
                lvi.SubItems.Add(it.stock.ToString());
                lvi.Tag = it;
                _searchResults.Items.Add(lvi);
            }
            if (_searchResults.Items.Count > 0)
                _searchResults.Items[0].Selected = true;
            _searchResults.EndUpdate();

            _statusLabel.Text = $"'{q}' → {items.Count} results  |  svc {svc} ms, round-trip {sw.ElapsedMilliseconds} ms";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Search error: {ex.Message}";
        }
    }

    void DoAddToBill()
    {
        if (_searchResults.SelectedItems.Count == 0) return;
        var it  = (ItemRow)_searchResults.SelectedItems[0].Tag;
        int qty = (int)_qty.Value;

        _lines.Add(new BillLine { item_id = it.id, name = it.name, unit_cents = it.unit_cents, qty = qty });

        var lvi = new ListViewItem(it.name);
        lvi.SubItems.Add(qty.ToString());
        lvi.SubItems.Add((it.unit_cents / 100.0).ToString("N2"));
        lvi.SubItems.Add((qty * it.unit_cents / 100.0).ToString("N2"));
        _billLines.Items.Add(lvi);
        RefreshTotal();
    }

    void RefreshTotal()
    {
        _totalCents = 0;
        foreach (var l in _lines) _totalCents += l.qty * l.unit_cents;
        _totalLabel.Text = $"Total: LKR {_totalCents / 100.0:N2}";
    }

    async void DoSaveBill()
    {
        if (_lines.Count == 0) { MessageBox.Show("Bill is empty."); return; }
        try
        {
            var payload = new
            {
                lines = _lines.ConvertAll(l => new { l.item_id, l.qty, l.unit_cents })
            };
            var sw      = System.Diagnostics.Stopwatch.StartNew();
            var content = new StringContent(
                JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");
            var resp = await _http.PostAsync("api/bills", content);
            sw.Stop();

            var obj    = JObject.Parse(await resp.Content.ReadAsStringAsync());
            long billId = obj["bill_id"].Value<long>();
            long svc    = obj["ms"].Value<long>();
            _statusLabel.Text = $"Bill #{billId} saved  |  svc {svc} ms, round-trip {sw.ElapsedMilliseconds} ms";
            DoClearBill();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Save error: {ex.Message}";
        }
    }

    void DoClearBill()
    {
        _lines.Clear();
        _billLines.Items.Clear();
        RefreshTotal();
    }

    class ItemRow { public long id, unit_cents, stock; public string code, name; }
}
