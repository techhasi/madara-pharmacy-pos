using System;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>A price quote for a customer. It reserves no stock and is not a bill.</summary>
    public static class QuotationHandler
    {
        private static readonly string[] Sellers = { "assistant", "preparer", "cashier", "owner" };

        private const string Select = @"SELECT q.id,q.quote_no,q.created_at,q.valid_until,q.sale_type,q.buyer_name,q.total_cents,u.display_name
                                        FROM quotations q JOIN users u ON u.id=q.created_by ";

        private static QuotationDto Map(System.Data.IDataRecord r) => new QuotationDto
        {
            Id = r.Int(0), QuoteNo = r.Str(1), CreatedAt = r.Str(2), ValidUntil = r.Str(3), Wholesale = r.Str(4) == "wholesale",
            BuyerName = r.Str(5), TotalCents = r.Num(6), CreatedBy = r.Str(7)
        };

        // ── POST /api/v1/quotations ──────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth(Sellers);
            var req = rc.Required<CreateQuotationRequest>();
            if (req.Lines == null || req.Lines.Count == 0 || req.Lines.Count > 500) throw new HttpException(400, "lines required");
            if (req.Lines.Any(l => l == null)) throw new HttpException(400, "a line is empty");
            if (req.Lines.Any(l => l.Qty <= 0 || l.Qty > 100000)) throw new HttpException(400, "qty must be a positive number");

            using (var conn = Db.Open())
            {
                string buyer = SlipHandler.Buyer(conn, info, req.Wholesale, req.BuyerName);
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    // priced by the shop, as a slip is
                    var lines = req.Lines.GroupBy(l => l.ItemId).Select(g =>
                    {
                        if (conn.Scalar("SELECT id FROM items WHERE id=@id AND active=1", ("@id", g.Key)) == null)
                            throw new HttpException(422, "item not found or inactive");
                        return new { Item = g.Key, Qty = g.Sum(l => l.Qty), Price = SlipHandler.Price(conn, g.Key, req.Wholesale) };
                    }).ToList();

                    string validUntil = DateTime.Today.AddDays(Db.GetIntSetting(conn, "quote_valid_days", 7))
                                                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    id = conn.Insert(@"INSERT INTO quotations(quote_no,created_by,valid_until,sale_type,buyer_name,total_cents)
                                       VALUES('tmp-'||hex(randomblob(8)),@u,@v,@t,@b,@total)",
                        ("@u", info.UserId), ("@v", validUntil), ("@t", req.Wholesale ? "wholesale" : "retail"), ("@b", buyer),
                        ("@total", lines.Sum(l => checked(l.Price * l.Qty))));
                    conn.Exec("UPDATE quotations SET quote_no=@n WHERE id=@id", ("@n", $"QT{id:D6}"), ("@id", id));
                    foreach (var l in lines)
                        conn.Exec(@"INSERT INTO quotation_lines(quotation_id,item_id,qty,unit_price_cents,line_total_cents)
                                    VALUES(@q,@i,@n,@p,@t)",
                            ("@q", id), ("@i", l.Item), ("@n", l.Qty), ("@p", l.Price), ("@t", l.Price * l.Qty));
                });
                return Load(conn, id);
            }
        }

        // ── GET /api/v1/quotations ───────────────────────────────────────────
        public static object List(RequestContext rc)
        {
            rc.Auth(Sellers);
            using (var conn = Db.Open())
                return new QuotationListResponse { Quotations = conn.Rows(Select + "WHERE q.removed_at IS NULL ORDER BY q.id DESC LIMIT 100", Map) };
        }

        // ── GET /api/v1/quotations/{id} ──────────────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth(Sellers);
            using (var conn = Db.Open()) return Load(conn, rc.RouteId());
        }

        private static QuotationDto Load(SQLiteConnection conn, long id)
        {
            var quote = conn.Rows(Select + "WHERE q.id=@id AND q.removed_at IS NULL", Map, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "quotation not found");
            quote.Lines = conn.Rows(@"SELECT l.item_id,i.name,l.qty,l.unit_price_cents,l.line_total_cents
                                      FROM quotation_lines l JOIN items i ON i.id=l.item_id WHERE l.quotation_id=@id ORDER BY l.id",
                r => new QuotationLineDto { ItemId = r.Int(0), Name = r.Str(1), Qty = r.Int(2), UnitPriceCents = r.Num(3), LineTotalCents = r.Num(4) },
                ("@id", id));
            return quote;
        }
    }
}
