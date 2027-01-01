using System;
using System.Collections.Generic;
using System.Drawing;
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
            public Func<ListViewItem, string> Tip;      // of a long list: asked for the row under the pointer only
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
            list.MouseMove += ShowTip;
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
            var need = columns.Select((c, i) => new[] { Widest(rows.Select(r => i < r.SubItems.Count ? r.SubItems[i].Text : "")) }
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
            string Tip(ListViewItem row) => !hidden && !cut ? "" : string.Join("\n", columns.Where((c, i) => i < row.SubItems.Count && row.SubItems[i].Text != "")
                .Select(c => c.Text + ": " + row.SubItems[c.Index].Text));
            // setting thousands of tooltips took a third of a second, so in a long list each is set as the pointer reaches it
            rule.Tip = rows.Length > LongList ? Tip : (Func<ListViewItem, string>)null;
            if (rule.Tip == null)
                foreach (var row in rows) Set(row, Tip(row));
        }

        private const int LongList = 500;

        private static void Set(ListViewItem row, string tip)
        {
            if (row.ToolTipText != tip) row.ToolTipText = tip;
        }

        private static void ShowTip(object sender, MouseEventArgs e)
        {
            var list = (ListView)sender;
            if (!Rules.TryGetValue(list, out var rule) || rule.Tip == null) return;
            var row = list.HitTest(e.Location).Item;
            if (row != null) Set(row, rule.Tip(row));
        }

        private static readonly Dictionary<char, int> CharWidths = new Dictionary<char, int>();

        /// <summary>
        /// The width of the widest of these cells. Measuring each of some 90,000 took seconds (QP-11), so in a long
        /// list only the hundred whose characters add up to the widest sums are measured.
        /// </summary>
        private static int Widest(IEnumerable<string> cells)
        {
            var texts = new HashSet<string>(cells);
            IEnumerable<string> measured = texts;
            if (texts.Count > LongList)
            {
                int Sum(string text)
                {
                    int sum = 0;
                    foreach (var ch in text)
                    {
                        if (!CharWidths.TryGetValue(ch, out var w))
                            CharWidths[ch] = w = TextRenderer.MeasureText(new string(ch, 10), Theme.Body, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                        sum += w;
                    }
                    return sum;
                }
                var sums = texts.Select(t => (Text: t, Sum: Sum(t))).ToList();
                measured = sums.OrderByDescending(x => x.Sum).Take(100).Select(x => x.Text);
            }
            return measured.Select(t => TextRenderer.MeasureText(t, Theme.Body).Width).DefaultIfEmpty(0).Max();
        }
    }
}
