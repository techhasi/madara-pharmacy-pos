using System.Drawing;
using System.Drawing.Drawing2D;

namespace Madara.Client
{
    public enum NavIcon { None, Dashboard, Slip, Cashier, Dispense, Returns, Bills, Items, Goods, Expiring, Prescriptions, Reports, Users, Settings, Banknote, Card, Menu, FullScreen, Labels, StockAdjust, Suppliers, MedicineSales, PurchaseOrders, Reorder, PriceUpdate, Claims, Attendance, Targets, Messages, StockCount, Customers, Accounts }

    /// <summary>Simple line icons on a 16x16 grid. Drawn here because Windows 8.1 has no icon font to rely on.</summary>
    public static class NavIcons
    {
        public static void Draw(Graphics g, NavIcon icon, int x, int y, Color colour)
        {
            var state = g.Save();
            g.TranslateTransform(x, y);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(colour, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                void L(float x1, float y1, float x2, float y2) => g.DrawLine(p, x1, y1, x2, y2);
                void Box(float l, float t, float w, float h) => g.DrawRectangle(p, l, t, w, h);
                void Ring(float l, float t, float w, float h) => g.DrawEllipse(p, l, t, w, h);
                switch (icon)
                {
                    case NavIcon.Dashboard: Box(1, 1, 5, 5); Box(10, 1, 5, 5); Box(1, 10, 5, 5); Box(10, 10, 5, 5); break;
                    case NavIcon.Slip: Box(3, 1, 10, 14); L(5.5f, 5, 10.5f, 5); L(5.5f, 8, 10.5f, 8); L(5.5f, 11, 8.5f, 11); break;
                    case NavIcon.Cashier: Box(1, 3, 14, 10); Ring(5.5f, 5.5f, 5, 5); break;
                    case NavIcon.Dispense: Box(2, 2, 12, 12); L(8, 5, 8, 11); L(5, 8, 11, 8); break;
                    case NavIcon.Returns: g.DrawArc(p, 3, 4, 11, 10, -90, 225); L(8, 4, 3, 4); L(3, 4, 5.5f, 1.5f); L(3, 4, 5.5f, 6.5f); break;
                    case NavIcon.Bills: g.DrawLines(p, new[] { new PointF(3, 15), new PointF(3, 1), new PointF(13, 1), new PointF(13, 15), new PointF(10.5f, 13), new PointF(8, 15), new PointF(5.5f, 13), new PointF(3, 15) }); L(6, 5, 10, 5); L(6, 8.5f, 10, 8.5f); break;
                    case NavIcon.Items:      // a carton
                        g.DrawPolygon(p, new[] { new PointF(8, 1.5f), new PointF(14.5f, 4.5f), new PointF(14.5f, 11.5f), new PointF(8, 14.5f), new PointF(1.5f, 11.5f), new PointF(1.5f, 4.5f) });
                        L(1.5f, 4.5f, 8, 7.5f); L(8, 7.5f, 14.5f, 4.5f); L(8, 7.5f, 8, 14.5f); break;
                    case NavIcon.StockAdjust:      // up and down
                        L(4.5f, 14, 4.5f, 2); L(2, 4.5f, 4.5f, 2); L(7, 4.5f, 4.5f, 2); L(11.5f, 2, 11.5f, 14); L(9, 11.5f, 11.5f, 14); L(14, 11.5f, 11.5f, 14); break;
                    case NavIcon.Suppliers:      // a delivery lorry
                        Box(1, 3.5f, 8.5f, 8); g.DrawLines(p, new[] { new PointF(9.5f, 6), new PointF(12.5f, 6), new PointF(15, 9), new PointF(15, 11.5f), new PointF(9.5f, 11.5f) });
                        Ring(2.5f, 10.5f, 3, 3); Ring(10.5f, 10.5f, 3, 3); break;
                    case NavIcon.MedicineSales:      // a capsule
                        g.TranslateTransform(8, 8); g.RotateTransform(-45);
                        g.DrawArc(p, -7.5f, -3.5f, 7, 7, 90, 180); g.DrawArc(p, 0.5f, -3.5f, 7, 7, -90, 180);
                        L(-4, -3.5f, 4, -3.5f); L(-4, 3.5f, 4, 3.5f); L(0, -3.5f, 0, 3.5f); break;
                    case NavIcon.Goods: Box(2, 5, 12, 9); L(2, 5, 4, 2); L(4, 2, 12, 2); L(12, 2, 14, 5); L(8, 7, 8, 12); L(5.8f, 10, 8, 12); L(10.2f, 10, 8, 12); break;
                    case NavIcon.Expiring: Ring(1.5f, 1.5f, 13, 13); L(8, 4.5f, 8, 8); L(8, 8, 11, 10); break;
                    case NavIcon.Prescriptions: Box(3, 3, 10, 12); Box(5.5f, 1, 5, 3); L(5.5f, 8, 10.5f, 8); L(5.5f, 11, 10.5f, 11); break;
                    case NavIcon.Reports: L(1.5f, 1, 1.5f, 14.5f); L(1.5f, 14.5f, 15, 14.5f); L(5, 14, 5, 9); L(9, 14, 9, 4); L(13, 14, 13, 7); break;
                    case NavIcon.Users: Ring(5, 1.5f, 6, 6); g.DrawArc(p, 2, 9.5f, 12, 11, 180, 180); break;
                    case NavIcon.Settings: L(2, 4, 14, 4); Ring(8.5f, 2, 4, 4); L(2, 12, 14, 12); Ring(3.5f, 10, 4, 4); break;
                    case NavIcon.Banknote: Box(1, 3.5f, 14, 9); Ring(5.8f, 5.8f, 4.4f, 4.4f); L(3.3f, 8, 3.7f, 8); L(12.3f, 8, 12.7f, 8); break;
                    case NavIcon.Card: Box(1, 3, 14, 10); L(1, 6, 15, 6); L(3.5f, 10, 7, 10); break;
                    case NavIcon.Menu: L(2, 4, 14, 4); L(2, 8, 14, 8); L(2, 12, 14, 12); break;
                    case NavIcon.Labels: g.DrawPolygon(p, new[] { new PointF(1.5f, 2), new PointF(8, 2), new PointF(14.5f, 8.5f), new PointF(8.5f, 14.5f), new PointF(1.5f, 7.5f) }); Ring(4, 4.5f, 2.2f, 2.2f); break;
                    case NavIcon.PurchaseOrders:      // an order sheet with an arrow going out
                        g.DrawLines(p, new[] { new PointF(10, 9), new PointF(10, 1), new PointF(2, 1), new PointF(2, 15), new PointF(10, 15) });
                        L(4.5f, 5, 7.5f, 5); L(4.5f, 8, 7.5f, 8); L(7.5f, 12, 15, 12); L(12.5f, 9.5f, 15, 12); L(12.5f, 14.5f, 15, 12); break;
                    case NavIcon.Reorder:      // round again
                        g.DrawArc(p, 2, 2, 12, 12, 30, 140); g.DrawArc(p, 2, 2, 12, 12, 210, 140);
                        L(13.5f, 2.5f, 13.2f, 6.2f); L(9.8f, 5.5f, 13.2f, 6.2f); L(2.5f, 13.5f, 2.8f, 9.8f); L(6.2f, 10.5f, 2.8f, 9.8f); break;
                    case NavIcon.PriceUpdate:      // a percent sign
                        L(3, 13, 13, 3); Ring(2, 2, 4.5f, 4.5f); Ring(9.5f, 9.5f, 4.5f, 4.5f); break;
                    case NavIcon.Claims:      // a shield with a tick
                        g.DrawPolygon(p, new[] { new PointF(8, 1), new PointF(14, 3.5f), new PointF(13, 10.5f), new PointF(8, 15), new PointF(3, 10.5f), new PointF(2, 3.5f) });
                        L(5.3f, 7.8f, 7.3f, 9.8f); L(7.3f, 9.8f, 10.8f, 5.8f); break;
                    case NavIcon.Attendance: Box(1.5f, 3, 13, 12); L(1.5f, 6.5f, 14.5f, 6.5f); L(5, 1, 5, 4); L(11, 1, 11, 4); L(5.5f, 10.5f, 7.3f, 12.3f); L(7.3f, 12.3f, 10.8f, 8.8f); break;
                    case NavIcon.Targets: Ring(1, 1, 14, 14); Ring(4.5f, 4.5f, 7, 7); Ring(7, 7, 2, 2); break;
                    case NavIcon.Messages: g.DrawPolygon(p, new[] { new PointF(1.5f, 2.5f), new PointF(14.5f, 2.5f), new PointF(14.5f, 11), new PointF(7, 11), new PointF(3.5f, 14.5f), new PointF(3.5f, 11), new PointF(1.5f, 11) }); L(4.5f, 5.5f, 11.5f, 5.5f); L(4.5f, 8, 9, 8); break;
                    case NavIcon.StockCount:      // a clipboard with a tick
                        Box(2.5f, 2.5f, 11, 12.5f); Box(5.5f, 1, 5, 3); L(5, 9.5f, 7, 12); L(7, 12, 11.5f, 6.5f); break;
                    case NavIcon.Customers: Ring(3.5f, 2, 5, 5); g.DrawArc(p, 1, 9, 10, 10, 180, 180); Ring(10.5f, 3.5f, 3.5f, 3.5f); g.DrawArc(p, 9, 9.5f, 6.5f, 7, 270, 90); break;
                    case NavIcon.Accounts: Box(1.5f, 4.5f, 13, 9.5f); L(1.5f, 4.5f, 11, 1.5f); L(11, 1.5f, 11, 4.5f); Box(9.5f, 8, 5, 3); break;      // a wallet
                    case NavIcon.FullScreen:
                        L(2, 6, 2, 2); L(2, 2, 6, 2); L(10, 2, 14, 2); L(14, 2, 14, 6);
                        L(14, 10, 14, 14); L(14, 14, 10, 14); L(6, 14, 2, 14); L(2, 14, 2, 10); break;
                }
            }
            g.Restore(state);
        }
    }
}
