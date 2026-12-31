using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Madara.Client.Views
{
    /// <summary>The label parts of Settings: the phrase lists, and this counter's label printer and size.</summary>
    public partial class SettingsView
    {
        private const string LabelPrinterDefault = "Windows default printer";

        internal ComboBox LabelPrinters, LabelSizes;
        private string _shownLabel;

        /// <summary>Settings holding one phrase per line.</summary>
        private static bool IsList(string key)
            => key == "label_frequencies" || key == "label_sides" || key == "label_meals" || key == "label_instructions"
               || key == "label_syrup_instructions" || key == "label_drops_instructions" || key == "card_companies";

        private static FieldPanel SettingField(string key, TextBox input)
        {
            if (IsTick(key))
            {
                // the hidden box keeps the value, so saving reads every setting the same way
                var tick = new CheckBox { Text = "Yes", Checked = input.Text == "1" };
                tick.CheckedChanged += (s, e) => input.Text = tick.Checked ? "1" : "0";
                var field = Make.Field(LabelOf(key), tick, 320);
                input.Visible = false;
                field.Controls.Add(input);
                return field;
            }
            if (!IsList(key)) return Make.Field(LabelOf(key), input, 320);
            input.AcceptsReturn = true;
            input.ScrollBars = ScrollBars.Vertical;
            input.Height = 100;
            return new FieldPanel(LabelOf(key), input, 320) { Height = 132 };
        }

        private void AddLabelPrinter(IEnumerable<string> installed)
        {
            var choice = LabelChoice.Load();
            LabelPrinters = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Font = Theme.Input };
            LabelPrinters.Items.Add(LabelPrinterDefault);
            LabelPrinters.Items.AddRange(installed.Cast<object>().ToArray());
            LabelPrinters.SelectedIndex = Math.Max(0, LabelPrinters.Items.IndexOf(choice.Printer));
            LabelSizes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Font = Theme.Input };
            LabelSizes.Items.AddRange(LabelSize.All);
            LabelSizes.SelectedItem = LabelSize.Find(choice.Size);
            _shownLabel = LabelShown;

            _printers.Controls.Add(new Label { Text = "Label printer for this counter", AutoSize = true, Font = Theme.Heading, Margin = new Padding(4, 16, 4, 4) });
            _printers.Controls.Add(Make.Field("Label printer", LabelPrinters, 320));
            _printers.Controls.Add(Make.Field("Label size", LabelSizes, 320));
            var test = Make.Button("Print test label", TestLabel);
            test.Margin = new Padding(4, 8, 4, 4);
            _printers.Controls.Add(test);
        }

        private string LabelShown => LabelPrinters.SelectedIndex + "/" + LabelSizes.SelectedIndex;

        private bool SaveLabelPrinter()
        {
            var choice = new LabelChoice
            {
                Printer = LabelPrinters.SelectedIndex <= 0 ? "" : (string)LabelPrinters.SelectedItem,
                Size = ((LabelSize)LabelSizes.SelectedItem).Key
            };
            if (!choice.Save()) return false;
            _shownLabel = LabelShown;
            return true;
        }

        private void TestLabel()
        {
            if (!SaveLabelPrinter()) return;
            string Value(string key) => Inputs.TryGetValue(key, out var box) ? box.Text : "";
            Labels.Print(Labels.TestLabel(Value("shop_name"), Value("shop_phone")), LabelSize.Find(LabelChoice.Load().Size), 1);
            Say("Test label sent. This printer is now used for labels on this PC.");
        }
    }
}
