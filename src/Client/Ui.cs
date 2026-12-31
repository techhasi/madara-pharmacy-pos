using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Madara.Client
{
    /// <summary>One input in a pop-up form.</summary>
    public class Field
    {
        public string Name, Label, Value = "";
        public bool Secret, Check;
        public string[] Options;

        public static Field Text(string name, string label, string value = "") => new Field { Name = name, Label = label, Value = value ?? "" };
        public static Field Password(string name, string label) => new Field { Name = name, Label = label, Secret = true };
        public static Field Flag(string name, string label, bool value = false) => new Field { Name = name, Label = label, Check = true, Value = value ? "1" : "" };
        public static Field Choice(string name, string label, string[] options, string value = null)
            => new Field { Name = name, Label = label, Options = options, Value = value ?? options.FirstOrDefault() ?? "" };
    }

    /// <summary>All pop-ups go through here so tests can answer them.</summary>
    public static class Ui
    {
        public static Action<string> Info = m => MessageBox.Show(m, "Madara POS", MessageBoxButtons.OK, MessageBoxIcon.Information);
        public static Action<string> Error = m => MessageBox.Show(m, "Madara POS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        public static Func<string, bool> Confirm = m =>
            MessageBox.Show(m, "Madara POS", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

        /// <summary>One record laid out to be read. True when its Print button was chosen.</summary>
        public static Func<Views.DetailSheet, bool> Details = Views.DetailsDialog.ShowSheet;

        /// <summary>A warning with one named action and Cancel. True when the action was chosen.</summary>
        public static Func<string, string, bool> Warn = ShowWarning;

        internal static bool ShowWarning(string message, string action)
        {
            using (var form = new Form
            {
                Text = "Madara POS", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false, MinimizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Card, ForeColor = Theme.Ink, Font = Theme.Body
            })
            {
                var table = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(20) };
                table.Controls.Add(new Label { Text = message, AutoSize = true, MaximumSize = new Size(360, 0), Margin = new Padding(3, 3, 3, 14) });
                var ok = new FlatButton { Text = action, DialogResult = DialogResult.OK, Kind = ButtonKind.Primary, Width = 170, Key = "Enter" };
                var cancel = new FlatButton { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 120, Key = "Esc" };
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right };
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(ok);
                table.Controls.Add(buttons);
                form.Controls.Add(table);
                form.AcceptButton = ok;
                form.CancelButton = cancel;
                return form.ShowDialog() == DialogResult.OK;
            }
        }

        /// <summary>Returns the entered values by name, or null when the user cancels.</summary>
        public static Func<string, Field[], Dictionary<string, string>> Ask = ShowForm;

        internal static Dictionary<string, string> ShowForm(string title, Field[] fields)
        {
            using (var form = new Form
            {
                Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false, MinimizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Card, ForeColor = Theme.Ink,
                Font = Theme.Body
            })
            {
                var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(20) };
                var inputs = new Dictionary<string, Control>();
                foreach (var f in fields)
                {
                    Control input;
                    if (f.Check) input = new CheckBox { Checked = f.Value == "1", AutoSize = true };
                    else if (f.Options != null)
                    {
                        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
                        combo.Items.AddRange(f.Options);
                        combo.SelectedItem = f.Value;
                        input = combo;
                    }
                    else input = new TextBox { Text = f.Value, Width = 280, UseSystemPasswordChar = f.Secret };
                    table.Controls.Add(new Label { Text = f.Label, AutoSize = true, Anchor = AnchorStyles.Left });
                    table.Controls.Add(f.Check ? input : new InputBox(input) { Width = 300 });
                    inputs[f.Name] = input;
                }

                var ok = new FlatButton { Text = "OK", DialogResult = DialogResult.OK, Kind = ButtonKind.Primary, Width = 120, Key = "Enter" };
                var cancel = new FlatButton { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 120, Key = "Esc" };
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right };
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(ok);
                table.Controls.Add(buttons);
                table.SetColumnSpan(buttons, 2);
                form.Controls.Add(table);
                form.AcceptButton = ok;
                form.CancelButton = cancel;

                if (form.ShowDialog() != DialogResult.OK) return null;
                return inputs.ToDictionary(p => p.Key, p =>
                    p.Value is CheckBox c ? (c.Checked ? "1" : "") : p.Value.Text);
            }
        }
    }

    /// <summary>Small layout helpers shared by the screens.</summary>
    public static class Make
    {
        /// <summary>No colour gives an outlined button; Firebrick a red one; any other colour the main action.</summary>
        public static Button Button(string text, Action click, Color? back = null)
        {
            var b = new FlatButton
            {
                Text = text, AutoSize = true, Margin = new Padding(4),
                Kind = back == null ? ButtonKind.Secondary : back == Color.Firebrick ? ButtonKind.Danger : ButtonKind.Primary
            };
            b.Click += (s, e) => click();
            return b;
        }

        public static Label Label(string text, bool bold = false) => new Label
        {
            Text = text, AutoSize = true, Margin = new Padding(8, 12, 2, 4),
            Font = bold ? Theme.Heading : Theme.Body, ForeColor = bold ? Theme.Ink : Theme.Muted
        };

        public static TextBox Box(int width, Action onEnter = null)
        {
            var t = new TextBox { Width = width, Margin = new Padding(4, 9, 4, 4), BorderStyle = BorderStyle.FixedSingle, Font = Theme.Px("Segoe UI", 11f) };
            if (onEnter != null)
                t.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; onEnter(); } };
            return t;
        }

        public static ComboBox Combo(int width) => new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Margin = new Padding(4, 9, 4, 4),
            FlatStyle = FlatStyle.Flat, Font = Theme.Px("Segoe UI", 11f)
        };

        public static FlowLayoutPanel Row(DockStyle dock, params Control[] controls)
        {
            var row = new FlowLayoutPanel { Dock = dock, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 2, 0, 6) };
            // where a row has captioned inputs, everything else lines up with the inputs rather than the captions
            void Align()
            {
                if (!row.Controls.OfType<FieldPanel>().Any()) return;
                foreach (Control c in row.Controls)
                {
                    if (c is FieldPanel) continue;
                    c.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
                }
            }
            row.ControlAdded += (s, e) => Align();
            row.Controls.AddRange(controls);
            Align();
            return row;
        }

        /// <summary>A caption above a filled input. The control passed in is still the one to read and write.</summary>
        public static FieldPanel Field(string caption, Control input, int width = 0)
            => new FieldPanel(caption, input, width > 0 ? width : input.Width + 20);

        public static CardPanel Fill(Control content)
        {
            var card = new CardPanel { Dock = DockStyle.Fill };
            content.Dock = DockStyle.Fill;
            card.Controls.Add(content);
            return card;
        }

        /// <summary>A details list; columns are "Title:width", with ":r" for right-aligned figures.</summary>
        public static ListView Grid(params string[] columns)
        {
            var list = new ListView { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
            foreach (var c in columns)
            {
                var parts = c.Split(':');
                list.Columns.Add(parts[0], int.Parse(parts[1]), parts.Length > 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left)
                    .Tag = int.Parse(parts[1]);         // the designed width, for Theme.FitColumns
            }
            Theme.Style(list);
            Theme.EnableSort(list);
            return list;
        }

        public static ListViewItem Add(this ListView list, object tag, params object[] cells)
        {
            var row = new ListViewItem(cells.Select(c => Convert.ToString(c, CultureInfo.InvariantCulture)).ToArray()) { Tag = tag };
            list.Items.Add(row);
            return row;
        }

        public static T Selected<T>(this ListView list) where T : class
            => list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as T;
    }

    public static class Fmt
    {
        /// <summary>The service sends UTC; staff read local time.</summary>
        public static string Time(string utc)
            => DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)
                ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : utc ?? "";

        /// <summary>A time the service already gave in local time, such as the last backup.</summary>
        public static string LocalTime(string value)
            => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t)
                ? t.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : value ?? "";

        public static int DaysTo(string date)
            => DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? (int)(d - DateTime.Today).TotalDays : int.MaxValue;

        /// <summary>Red under 7 days, orange under 30 (US-10).</summary>
        public static Color ExpiryColor(string date)
        {
            int days = DaysTo(date);
            return days < 7 ? Theme.Danger : days < 30 ? Theme.Warning : SystemColors.WindowText;
        }

        /// <summary>The same two thresholds as a whole-row tint; empty when the date needs no mark.</summary>
        public static Color ExpiryTint(string date)
        {
            int days = DaysTo(date);
            return days < 7 ? Theme.TintRed : days < 30 ? Theme.TintOrange : Color.Empty;
        }
    }
}
