using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Madara.Client.Views
{
    /// <summary>
    /// Column widths for lists with a name column: figures and numbers are shown in full, the name keeps a readable
    /// width, and in a narrow window the least important columns are hidden (their values go to the row's tooltip).
    /// </summary>
    internal static class ColumnFit
    {
        private class Rule
        {
            public int Name, Minimum;
            public string[] HideFirst;
        }

        private static readonly ConditionalWeakTable<ListView, Rule> Rules = new ConditionalWeakTable<ListView, Rule>();

        /// <summary>Sets the rule and keeps it applied on resize. Call <see cref="Fit"/> after filling the list.</summary>
        /// <param name="name">The column that takes what is left.</param>
        /// <param name="minimum">The least the name column should have before another column is hidden.</param>
        /// <param name="hideFirst">Headers of the columns that may be hidden, least important first; never column 0.</param>
        public static void Keep(ListView list, int name, int minimum, params string[] hideFirst)
        {
            Rules.Remove(list);
            Rules.Add(list, new Rule { Name = name, Minimum = minimum, HideFirst = hideFirst });
            list.ShowItemToolTips = true;      // set once: changing it later makes Windows rebuild the list
            Theme.OnResize(list, () => Fit(list));
        }

        public static void Fit(ListView list)
        {
            if (!Rules.TryGetValue(list, out var rule) || list.Width <= 0 || list.Columns.Count == 0) return;
            // room for the vertical scrollbar is always kept: it can appear without any resize
            int room = list.Width - SystemInformation.VerticalScrollBarWidth - 4;
            var columns = list.Columns.Cast<ColumnHeader>().ToArray();
            var rows = list.Items.Cast<ListViewItem>().ToArray();
            int sort = list.HeaderStyle == ColumnHeaderStyle.Clickable ? 10 : 0;
            var need = columns.Select((c, i) => rows
                .Select(r => i < r.SubItems.Count ? TextRenderer.MeasureText(r.SubItems[i].Text, Theme.Body).Width : 0)
                .Concat(new[] { TextRenderer.MeasureText(c.Text.ToUpperInvariant(), Theme.Small).Width + sort })
                .Max() + 18).ToArray();
            int wanted = Math.Max(rule.Minimum, need[rule.Name]);

            var shown = columns.Select(c => true).ToArray();
            int Others() => need.Where((w, i) => i != rule.Name && shown[i]).Sum();
            foreach (var header in rule.HideFirst)
            {
                if (Others() + wanted <= room) break;
                int at = Array.FindIndex(columns, c => c.Text == header);
                if (at > 0 && at != rule.Name) shown[at] = false;
            }

            // the designed widths come back only out of what the name does not need
            var extra = columns.Select((c, i) => i != rule.Name && shown[i] ? Math.Max(0, (c.Tag as int? ?? 0) - need[i]) : 0).ToArray();
            long spare = Math.Max(0, room - wanted - Others()), asked = extra.Sum();
            var widths = need.Select((w, i) => !shown[i] ? 0 : asked == 0 ? w : w + (int)(extra[i] * Math.Min(spare, asked) / asked)).ToArray();
            widths[rule.Name] = Math.Max(90, room - widths.Where((w, i) => i != rule.Name).Sum());

            list.BeginUpdate();
            for (int i = 0; i < columns.Length; i++) columns[i].Width = widths[i];
            list.EndUpdate();

            // whatever is hidden or cut can still be read by resting the pointer on the row
            bool hidden = shown.Contains(false), cut = need[rule.Name] > widths[rule.Name];
            foreach (var row in rows)
                row.ToolTipText = !hidden && !cut ? "" : string.Join("\n", columns.Where((c, i) => i < row.SubItems.Count && row.SubItems[i].Text != "")
                    .Select(c => c.Text + ": " + row.SubItems[c.Index].Text));
        }
    }
}
