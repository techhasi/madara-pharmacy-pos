using System;
using System.Linq;
using System.Windows.Forms;

namespace Madara.Client
{
    /// <summary>A row of buttons of which one is chosen, each showing how many records it holds.</summary>
    public class FilterBar : FlowLayoutPanel
    {
        private readonly (string Value, string Text)[] _choices;
        private readonly FlatButton[] _buttons;
        private string _current = "";
        private string _alarm;
        private ToolTip _tips;

        public FilterBar(Action changed, params (string Value, string Text)[] choices)
        {
            _choices = choices;
            Dock = DockStyle.Top;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(0, 0, 0, 6);
            _buttons = choices.Select(c =>
            {
                var button = new FlatButton { Text = c.Text, AutoSize = true, Margin = new Padding(4, 2, 2, 2) };
                button.Click += (s, e) => { Current = c.Value; changed(); };
                Controls.Add(button);
                return button;
            }).ToArray();
            Current = "";
        }

        internal string Current
        {
            get => _current;
            set
            {
                _current = value ?? "";
                for (int i = 0; i < _buttons.Length; i++)
                {
                    bool alarm = _choices[i].Value == _alarm, chosen = _choices[i].Value == _current;
                    _buttons[i].Kind = chosen ? alarm ? ButtonKind.Danger : ButtonKind.Primary
                        : alarm ? ButtonKind.Alert : ButtonKind.Secondary;
                    _buttons[i].Invalidate();
                }
            }
        }

        /// <summary>Words shown when the pointer rests on one choice.</summary>
        public void Tip(string value, string text)
        {
            if (_tips == null)
            {
                _tips = new ToolTip();
                Disposed += (s, e) => _tips.Dispose();
            }
            _tips.SetToolTip(Button(value), text);
        }

        internal string TipOf(string value) => _tips?.GetToolTip(Button(value)) ?? "";

        private FlatButton Button(string value) => _buttons[Array.FindIndex(_choices, c => c.Value == value)];

        /// <summary>Marks one choice in red, chosen or not: something there needs attention.</summary>
        public void Alarm(string value)
        {
            _alarm = value;
            Current = _current;
        }

        /// <summary>Counts in the order the choices were given.</summary>
        public void Counts(params int[] counts)
        {
            for (int i = 0; i < _buttons.Length && i < counts.Length; i++) _buttons[i].Text = $"{_choices[i].Text}  {counts[i]}";
        }
    }
}
