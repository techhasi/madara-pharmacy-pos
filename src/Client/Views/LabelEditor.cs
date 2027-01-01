using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Madara.Client.Views
{
    /// <summary>The fields of a dosage label, a preview and Print. Used by the Labels screen and the pop-up.</summary>
    public class LabelEditor : UserControl
    {
        internal static readonly string[] Units = { "ml", "tsp", "drops", "tablets", "apply" };

        internal readonly TextBox Medicine = Input(), Patient = Input(), Amount = Input(), Days = Input(),
                                  Date = Input(), BillNo = Input(), Instructions = Input();
        internal readonly ComboBox Unit = Choice(ComboBoxStyle.DropDownList), Frequency = Choice(ComboBoxStyle.DropDown),
                                   Side = Choice(ComboBoxStyle.DropDown), Meals = Choice(ComboBoxStyle.DropDown),
                                   QuickPick = Choice(ComboBoxStyle.DropDownList), Size_ = Choice(ComboBoxStyle.DropDownList);
        internal readonly NumericUpDown Copies = new NumericUpDown { Minimum = 1, Maximum = 50, Value = 1, Font = Theme.Input, BorderStyle = BorderStyle.None };
        internal readonly Label Warning = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Danger, Font = Theme.Small };
        internal readonly Button PrintButton;
        private readonly PictureBox _preview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
        private LabelSettings _settings = new LabelSettings();
        private bool _filling;
        private int _itemId, _billLineId;       // what the label is for, for the print log
        private Panel _bottom;

        /// <summary>The pop-up gives the preview less, so that every box is in view.</summary>
        internal int PreviewHeight { set => _bottom.Height = value; }

        private static TextBox Input() => new TextBox { Font = Theme.Input };
        private static ComboBox Choice(ComboBoxStyle style) => new ComboBox { DropDownStyle = style, FlatStyle = FlatStyle.Flat, Font = Theme.Input };

        /// <summary>This PC's label size, with its own entry when the owner typed one.</summary>
        private void ShowStock()
        {
            var stock = LabelChoice.Load().Stock;
            Size_.Items.Clear();
            Size_.Items.AddRange(LabelSize.All);
            if (stock.Key == LabelSize.CustomKey) Size_.Items.Add(stock);
            Size_.SelectedItem = stock.Key == LabelSize.CustomKey ? stock : LabelSize.Find(stock.Key);
        }

        public LabelEditor()
        {
            Font = Theme.Body;
            BackColor = Theme.Card;
            Unit.Items.AddRange(Units);
            Unit.SelectedIndex = 0;
            ShowStock();
            // Settings may have changed the size since this page was built
            VisibleChanged += (s, e) => { if (Visible) ShowStock(); };
            Instructions.Multiline = true;
            Instructions.AcceptsReturn = true;
            Instructions.Height = 68;
            Date.Text = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var fields = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };
            var syrup = Make.Button("Syrup / liquid", () => Template("ml"));
            var drops = Make.Button("Eye / ear drops", () => Template("drops"));
            var templates = Make.Row(DockStyle.None, syrup, drops);
            fields.Controls.Add(templates);
            fields.SetFlowBreak(templates, true);

            var wide = new List<FieldPanel>();
            void Field(string caption, Control input, int width, int height = 56)
            {
                var field = new FieldPanel(caption, input, width) { Height = height };
                if (width > 400) wide.Add(field);
                fields.Controls.Add(field);
            }
            // the full-width fields narrow with a small window instead of scrolling sideways
            fields.SizeChanged += (s, e) =>
            {
                // the outer width, which the scrollbars do not change, so this cannot set itself off again
                int width = Math.Max(230, Math.Min(468, fields.Width - SystemInformation.VerticalScrollBarWidth - 10));
                if (wide[0].Width == width) return;
                foreach (var field in wide) field.Width = width;
                // WinForms keeps a stale sideways scrollbar unless scrolling is reset once the resize is over
                if (fields.IsHandleCreated) fields.BeginInvoke((Action)(() => { fields.AutoScroll = false; fields.AutoScroll = true; }));
            };
            Field("Medicine", Medicine, 468);
            Field("Patient name (optional, not saved)", Patient, 220);
            Field("Dose amount", Amount, 100);
            Field("Unit", Unit, 100);
            Field("How often", Frequency, 230);
            Field("Eye / ear side", Side, 150);
            Field("Meals", Meals, 150);
            Field("For how many days", Days, 150);
            Field("Extra instructions (one per line)", Instructions, 468, 100);
            Field("Add a phrase", QuickPick, 468);
            Field("Date", Date, 150);
            Field("Invoice no", BillNo, 150);
            Field("Copies", Copies, 100);

            PrintButton = Make.Button("Print label", () => PrintLabel(), Color.DarkGreen);
            PrintButton.AutoSize = false;
            PrintButton.Dock = DockStyle.Bottom;
            PrintButton.Height = 40;
            var side = new Panel { Dock = DockStyle.Right, Width = 180, Padding = new Padding(8, 0, 0, 0) };
            side.Controls.Add(Warning);
            side.Controls.Add(new FieldPanel("Label size on this PC", Size_, 172) { Dock = DockStyle.Top });
            side.Controls.Add(PrintButton);
            var bottom = _bottom = new Panel { Dock = DockStyle.Bottom, Height = 176, Padding = new Padding(4, 8, 4, 4) };
            var paper = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Page, Padding = new Padding(8) };
            paper.Controls.Add(_preview);
            bottom.Controls.Add(paper);
            bottom.Controls.Add(side);

            Controls.Add(fields);
            Controls.Add(bottom);

            foreach (var box in new[] { Medicine, Patient, Amount, Days, Date, BillNo, Instructions }) box.TextChanged += (s, e) => Preview();
            foreach (var combo in new[] { Frequency, Side, Meals }) combo.TextChanged += (s, e) => Preview();
            Unit.SelectedIndexChanged += (s, e) =>
            {
                Side.Enabled = (string)Unit.SelectedItem == "drops";
                if (!Side.Enabled) Side.Text = "";
                Preview();
            };
            Side.Enabled = false;
            QuickPick.SelectionChangeCommitted += (s, e) => { AddPhrase((string)QuickPick.SelectedItem); QuickPick.SelectedIndex = -1; };
            Size_.SelectionChangeCommitted += (s, e) => { var c = LabelChoice.Load(); c.Size = Chosen.Key; c.Save(); };
            Size_.SelectedIndexChanged += (s, e) => Preview();
            Disposed += (s, e) => _preview.Image?.Dispose();
            Preview();
        }

        internal LabelSize Chosen => (LabelSize)Size_.SelectedItem;

        /// <summary>Takes the shop's phrases; what has been typed stays.</summary>
        internal void Apply(LabelSettings settings)
        {
            _settings = settings;
            void Fill(ComboBox combo, IEnumerable<string> items)
            {
                string typed = combo.Text;
                combo.Items.Clear();
                combo.Items.AddRange(items.Cast<object>().ToArray());
                if (combo.DropDownStyle == ComboBoxStyle.DropDown) combo.Text = typed;
            }
            _filling = true;
            Fill(Frequency, new[] { "" }.Concat(settings.Frequencies));
            Fill(Side, new[] { "" }.Concat(settings.Sides));
            Fill(Meals, new[] { "" }.Concat(settings.Meals));
            Fill(QuickPick, settings.Instructions);
            _filling = false;
            Preview();
        }

        /// <summary>A new label: everything typed for the last one goes, the patient's name first of all.</summary>
        internal void Start(string medicine, string billNo = "", int itemId = 0, int billLineId = 0)
        {
            _itemId = itemId;
            _billLineId = billLineId;
            _filling = true;
            foreach (var box in new[] { Patient, Amount, Days, Instructions }) box.Clear();
            Frequency.Text = Meals.Text = Side.Text = "";
            Unit.SelectedIndex = 0;
            Copies.Value = 1;
            Date.Text = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Medicine.Text = medicine ?? "";
            BillNo.Text = billNo ?? "";
            _filling = false;
            Preview();
        }

        /// <summary>Presets the unit and the phrases that usually go with it.</summary>
        internal void Template(string unit)
        {
            Unit.SelectedItem = unit;
            Instructions.Text = string.Join("\r\n", unit == "drops" ? _settings.Drops : _settings.Syrup);
        }

        internal void AddPhrase(string phrase)
        {
            if (string.IsNullOrEmpty(phrase) || Instructions.Lines.Contains(phrase)) return;
            Instructions.Text = Instructions.Text.Trim().Length == 0 ? phrase : Instructions.Text.TrimEnd() + "\r\n" + phrase;
        }

        internal LabelData Data() => new LabelData
        {
            ShopName = _settings.ShopName, Phone = _settings.Phone, Medicine = Medicine.Text.Trim(), Patient = Patient.Text.Trim(),
            Amount = Amount.Text.Trim(), Unit = (string)Unit.SelectedItem, Frequency = Frequency.Text.Trim(), Side = Side.Text.Trim(),
            Meals = Meals.Text.Trim(), Days = Days.Text.Trim(), Instructions = Instructions.Text.Trim(), Date = Date.Text.Trim(), BillNo = BillNo.Text.Trim()
        };

        private void Preview()
        {
            if (_filling) return;
            var old = _preview.Image;
            _preview.Image = Labels.Render(Data(), Chosen, 203, out var fit);
            old?.Dispose();
            Warning.Text = fit.Fits ? "" : "Too much text for this label. Shorten it or choose a larger size.";
        }

        internal Task Logged = Task.CompletedTask;

        /// <summary>False, with the reason shown, when the label is not ready to print.</summary>
        internal bool PrintLabel()
        {
            var data = Data();
            string wrong = data.Medicine == "" ? "Enter the medicine name."
                         : data.Days != "" && !(int.TryParse(data.Days, NumberStyles.None, CultureInfo.InvariantCulture, out int days) && days > 0) ? "Days must be a whole number."
                         : null;
            if (wrong == null)
            {
                using (Labels.Render(data, Chosen, 100, out var fit))
                    if (!fit.Fits) wrong = "Too much text for this label. Shorten it or choose a larger size.";
            }
            if (wrong != null) { Ui.Error(wrong); return false; }
            if (!Labels.TryPrint(data, Chosen, (int)Copies.Value)) return false;
            Logged = PrintLog.Add(_settings.Api, "label", null, _itemId, _billLineId, data.Medicine);
            return true;
        }
    }

    /// <summary>The label form for one medicine, opened from a bill line or the product list.</summary>
    public class LabelDialog : Form
    {
        /// <summary>Replaced in tests.</summary>
        internal static Action<LabelDialog> Present = d => d.ShowDialog();

        internal readonly LabelEditor Editor = new LabelEditor { Dock = DockStyle.Fill };

        private LabelDialog()
        {
            Text = "Dosage label";
            Icon = Brand.AppIcon;
            Font = Theme.Body;
            BackColor = Theme.Card;
            ForeColor = Theme.Ink;
            ClientSize = new Size(780, 660);      // wide enough that no box starts below the fold
            MinimumSize = new Size(546, 560);
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            Padding = new Padding(10);
            Editor.PreviewHeight = 128;
            Controls.Add(Editor);
        }

        internal static async Task Open(Api api, string medicine, string billNo = "", int itemId = 0, int billLineId = 0)
        {
            var settings = await LabelSettings.Load(api);
            using (var dialog = new LabelDialog())
            {
                dialog.Editor.Apply(settings);
                dialog.Editor.Start(medicine, billNo, itemId, billLineId);
                Present(dialog);
            }
        }
    }
}
