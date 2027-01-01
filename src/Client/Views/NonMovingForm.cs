using System;
using System.Drawing;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>The full list behind the dashboard's non-moving card.</summary>
    internal class NonMovingForm : Form
    {
        /// <summary>Replaced in tests.</summary>
        public static Action<NonMovingForm> Open = form => form.ShowDialog();

        internal readonly ListView List;

        public NonMovingForm(NonMovingSummary summary)
        {
            Text = $"Not sold in {summary.Days} days";
            Font = Theme.Body;
            BackColor = Theme.Page;
            ForeColor = Theme.Ink;
            ClientSize = new Size(760, 480);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            Icon = Brand.AppIcon;
            ShowInTaskbar = false;
            KeyPreview = true;
            Padding = new Padding(12);
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };

            List = Make.Grid("Code:90", "Item:300", "Stock:70:r", "Value at cost Rs:130:r", "Last sold:110");
            foreach (var i in summary.Items) List.Add(i, i.Code, i.Name, i.Qty, Money.Format(i.ValueCents), i.LastSold ?? "never");
            Theme.ApplySort(List);
            Theme.KeepColumnsFitted(List);
            Controls.Add(Make.Fill(List));
            Controls.Add(new Label
            {
                Dock = DockStyle.Bottom, Height = 30, TextAlign = ContentAlignment.MiddleLeft,
                Text = summary.Count == 0 ? "Every item in stock has sold recently."
                    : $"{summary.Count} item(s), Rs {Money.Format(summary.ValueCents)} at cost.  Esc closes."
            });
        }
    }
}
