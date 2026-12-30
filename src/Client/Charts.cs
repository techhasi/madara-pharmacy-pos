using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Charting = System.Windows.Forms.DataVisualization.Charting;

namespace Madara.Client
{
    public class ChartPoint
    {
        public string Label, Value, Tip;
        public long Amount;
        public ChartPoint(string label, long amount, string value, string tip = null)
        { Label = label; Amount = amount; Value = value; Tip = tip ?? label + ": " + value; }
    }

    /// <summary>One series in one hue: columns for a time line, or ranked bars with a name and figure each.</summary>
    public class BarChart : Control
    {
        private readonly ToolTip _tip = new ToolTip();
        private readonly List<RectangleF> _hits = new List<RectangleF>();
        private IList<ChartPoint> _points = new List<ChartPoint>();
        private int _hover = -1;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Horizontal { get; set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Empty { get; set; } = "Nothing to show yet";

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public IList<ChartPoint> Points { get => _points; set { _points = value; _hover = -1; Invalidate(); } }

        public BarChart()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            Font = Theme.Small;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int at = _hits.FindIndex(r => r.Contains(e.Location));
            if (at != _hover)
            {
                _hover = at;
                _tip.SetToolTip(this, at < 0 ? "" : _points[at].Tip);
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void Dispose(bool disposing) { if (disposing) _tip.Dispose(); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            _hits.Clear();
            if (_points.Count == 0 || _points.All(p => p.Amount <= 0))
            {
                TextRenderer.DrawText(g, Empty, Font, ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            float max = _points.Max(p => p.Amount);
            if (Horizontal) Rows(g, max); else Columns(g, max);
        }

        private void Columns(Graphics g, float max)
        {
            float slot = (float)Width / _points.Count, bar = Math.Min(36, slot - 12), floor = Height - 20, room = floor - 20;
            using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, 0, floor, Width, floor);
            for (int i = 0; i < _points.Count; i++)
            {
                var p = _points[i];
                float h = p.Amount <= 0 ? 0 : Math.Max(3, room * p.Amount / max), x = i * slot + (slot - bar) / 2;
                Fill(g, new RectangleF(x, floor - h, bar, h), i, vertical: true);
                _hits.Add(new RectangleF(i * slot, 0, slot, Height));
                TextRenderer.DrawText(g, p.Label, Font, new Rectangle((int)(i * slot), Height - 18, (int)slot, 18), Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
                // only the latest and the hovered column carry a figure
                if (i == _points.Count - 1 || i == _hover)
                {
                    var size = TextRenderer.MeasureText(p.Value, Font);
                    int left = (int)Math.Max(0, Math.Min(Width - size.Width, x + bar / 2 - size.Width / 2f));
                    TextRenderer.DrawText(g, p.Value, Font, new Point(left, (int)(floor - h - 17)), Theme.Ink);
                }
            }
        }

        private void Rows(Graphics g, float max)
        {
            float row = Math.Min(36, (float)Height / _points.Count);
            for (int i = 0; i < _points.Count; i++)
            {
                var p = _points[i];
                int y = (int)(i * row), valueWidth = TextRenderer.MeasureText(p.Value, Font).Width;
                TextRenderer.DrawText(g, p.Label, Font, new Rectangle(0, y, Width - valueWidth - 4, 18), Theme.Muted,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, p.Value, Font, new Point(Width - valueWidth, y), Theme.Ink);
                Fill(g, new RectangleF(0, y + 19, p.Amount <= 0 ? 0 : Math.Max(4, Width * p.Amount / max), Math.Max(4, row - 26)), i, vertical: false);
                _hits.Add(new RectangleF(0, y, Width, row));
            }
        }

        /// <summary>Rounded at the data end only, square on the baseline.</summary>
        private void Fill(Graphics g, RectangleF r, int index, bool vertical)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            float d = Math.Min(8, Math.Min(r.Width, r.Height));
            using (var path = new GraphicsPath())
            using (var brush = new SolidBrush(index == _hover ? ControlPaint.Dark(Theme.Accent, 0.05f) : Theme.Accent))
            {
                if (vertical)
                {
                    path.AddArc(r.X, r.Y, d, d, 180, 90);
                    path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                    path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
                }
                else
                {
                    path.AddLine(r.X, r.Y, r.X, r.Y);
                    path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                    path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                    path.AddLine(r.X, r.Bottom, r.X, r.Y);
                }
                path.CloseFigure();
                g.FillPath(brush, path);
            }
        }
    }

    public enum ReportChartKind { Column, Line, Area, Bar, Doughnut }

    /// <summary>
    /// The charts on the Reports screen, using the chart control built into .NET Framework 4.8.
    /// One series in the accent hue; only the doughnut uses several colours, with a legend.
    /// </summary>
    internal class ReportChart : Panel
    {
        /// <summary>Categorical colours in a fixed order; grey is kept for "Other". Never cycled.</summary>
        public static readonly Color[] Palette =
        {
            Theme.Accent, Color.FromArgb(46, 98, 176), Color.FromArgb(214, 137, 16),
            Color.FromArgb(125, 80, 170), Color.FromArgb(190, 62, 98)
        };
        public static readonly Color OtherColour = Color.FromArgb(152, 162, 173);

        // the chart control throws when layout squeezes it to nothing, hence the minimum size
        private readonly Charting.Chart _chart = new Charting.Chart { Dock = DockStyle.Fill, BackColor = Theme.Card, MinimumSize = new Size(60, 60) };
        private readonly Label _empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Muted, BackColor = Theme.Card };

        /// <summary>Points drawn; 0 while the empty message shows.</summary>
        public int PointCount { get; private set; }
        public ReportChartKind Kind { get; private set; }
        public string Message { get; private set; } = "";

        public ReportChart()
        {
            BackColor = Theme.Card;
            Controls.Add(_chart);
            Controls.Add(_empty);
        }

        /// <summary>The chart as a picture for an export; null while the empty message shows.</summary>
        public byte[] Png()
        {
            if (PointCount == 0) return null;
            using (var png = new System.IO.MemoryStream())
            {
                _chart.SaveImage(png, Charting.ChartImageFormat.Png);
                return png.ToArray();
            }
        }

        /// <param name="colours">One per point, for the doughnut only.</param>
        /// <param name="units">The amounts are counts, not cents.</param>
        public void Draw(ReportChartKind kind, IList<ChartPoint> points, string empty, IList<Color> colours = null, bool units = false)
        {
            Kind = kind;
            _chart.Series.Clear();
            _chart.ChartAreas.Clear();
            _chart.Legends.Clear();
            bool any = points.Any(p => p.Amount != 0);      // a loss is drawn too
            PointCount = any ? points.Count : 0;
            _empty.Text = empty;
            Message = any ? "" : empty;
            _empty.Visible = !any;
            _chart.Visible = any;
            if (!any) return;

            var area = new Charting.ChartArea("main") { BackColor = Theme.Card };
            _chart.ChartAreas.Add(area);
            var series = new Charting.Series("values") { ChartArea = area.Name, Color = Theme.Accent };
            _chart.Series.Add(series);

            // plotting positions only: every figure shown is formatted from the integers
            foreach (var p in points)
            {
                var point = new Charting.DataPoint { AxisLabel = Short(p.Label), ToolTip = p.Tip };
                point.SetValueY(units ? p.Amount : p.Amount / 100m);
                series.Points.Add(point);
            }

            if (kind == ReportChartKind.Doughnut)
            {
                series.ChartType = Charting.SeriesChartType.Doughnut;
                series["DoughnutRadius"] = "40";
                series["PieLabelStyle"] = "Disabled";
                series["PieStartAngle"] = "270";
                _chart.Legends.Add(new Charting.Legend
                {
                    Font = Theme.Small, ForeColor = Theme.Ink, BackColor = Theme.Card,
                    Docking = Charting.Docking.Right, Alignment = StringAlignment.Center
                });
                for (int i = 0; i < points.Count; i++)
                {
                    var point = series.Points[i];
                    point.Color = colours != null && i < colours.Count ? colours[i] : OtherColour;
                    point.BorderColor = Theme.Card;
                    point.BorderWidth = 2;
                    point.LegendText = points[i].Label + "   " + points[i].Value;
                    point.LegendToolTip = points[i].Tip;
                }
                return;
            }

            series.ChartType = kind == ReportChartKind.Line ? Charting.SeriesChartType.Line
                : kind == ReportChartKind.Area ? Charting.SeriesChartType.Area
                : kind == ReportChartKind.Bar ? Charting.SeriesChartType.Bar : Charting.SeriesChartType.Column;
            if (kind == ReportChartKind.Line)
            {
                series.BorderWidth = 2;
                series.MarkerStyle = Charting.MarkerStyle.Circle;
                series.MarkerSize = 8;
            }
            else if (kind == ReportChartKind.Area)
            {
                series.Color = Color.FromArgb(70, Theme.Accent);
                series.BorderColor = Theme.Accent;
                series.BorderWidth = 2;
                series.MarkerStyle = Charting.MarkerStyle.Circle;
                series.MarkerSize = 6;
                series.MarkerColor = Theme.Accent;
            }
            else
            {
                series["PointWidth"] = "0.65";
                series["MaxPixelPointWidth"] = "28";
            }

            foreach (var axis in new[] { area.AxisX, area.AxisY })
            {
                axis.LineColor = Theme.Line;
                axis.MajorTickMark.Enabled = false;
                axis.LabelStyle.ForeColor = Theme.Ink;
                axis.LabelStyle.Font = Theme.Small;
                axis.IsLabelAutoFit = false;
            }
            area.AxisX.MajorGrid.Enabled = false;
            area.AxisY.MajorGrid.LineColor = Theme.Line;
            area.AxisY.LineWidth = 0;
            area.AxisY.LabelStyle.Format = units ? "#,##0" : "#,##0.##";
            area.AxisY.Title = units ? "Units" : "Rs";
            area.AxisY.TitleFont = Theme.Small;
            area.AxisY.TitleForeColor = Theme.Ink;
            if (kind == ReportChartKind.Bar)
            {
                area.AxisX.Interval = 1;
                area.AxisX.IsReversed = true;       // largest at the top
            }
            else
            {
                area.AxisX.Interval = Math.Max(1, (points.Count + 12) / 13);
                // many columns, each labelled: two rows of labels, or a word is broken across lines
                area.AxisX.LabelStyle.IsStaggered = points.Count > 10 && area.AxisX.Interval == 1;
            }
        }

        private static string Short(string label) => label.Length <= 26 ? label : label.Substring(0, 24) + "...";
    }
}
