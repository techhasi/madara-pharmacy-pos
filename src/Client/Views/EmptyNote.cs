using System.Drawing;
using System.Windows.Forms;

namespace Madara.Client.Views
{
    /// <summary>A line inside an empty list, under its header, that says why it is empty or what to do.</summary>
    internal static class EmptyNote
    {
        public static Label Make(string text) => new Label
        {
            Text = text, AutoSize = true, Location = new Point(8, 34), BackColor = Theme.Card, Font = Theme.Body, ForeColor = Theme.Muted, UseMnemonic = false
        };
    }
}
