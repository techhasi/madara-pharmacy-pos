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
                    _buttons[i].Kind = _choices[i].Value == _current ? ButtonKind.Primary : ButtonKind.Secondary;
                    _buttons[i].Invalidate();
                }
            }
        }

        /// <summary>Counts in the order the choices were given.</summary>
        public void Counts(params int[] counts)
        {
            for (int i = 0; i < _buttons.Length && i < counts.Length; i++) _buttons[i].Text = $"{_choices[i].Text}  {counts[i]}";
        }
    }
}
