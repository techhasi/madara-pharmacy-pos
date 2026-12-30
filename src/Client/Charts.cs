using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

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
}
