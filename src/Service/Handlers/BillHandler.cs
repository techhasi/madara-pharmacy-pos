using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Text.RegularExpressions;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class BillHandler
    {
        private static readonly HashSet<string> Methods = new HashSet<string>
            { "cash", "card", "lankaQR", "transfer", "wallet", "voucher", "cheque", "credit" };

        // ── POST /api/v1/bills ───────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("cashier", "owner");
            var req = rc.Required<CreateBillRequest>();
            Validate(req);

            using (var conn = Db.Open())
            {
                // outside the transaction: a wrong owner PIN must stay recorded
                UserRecord approver = null;
                if (!string.IsNullOrEmpty(req.OverridePin))
                {
                    // a wrong one stays counted against the address, as a wrong sign-in does
                    var attempt = rc.Logins.Begin(rc.From);
                    approver = Credentials.Verify(conn, req.OverrideUsername?.Trim(), req.OverridePin, rc.Station, rc.From);
                    rc.Logins.Forget(rc.From, attempt);
                    if (!approver.Roles.Contains("owner")) throw new HttpException(403, "only the owner can approve a discount");
                }

                // a card payment names one of the shop's card companies; no other payment does
                var companies = SettingsHandler.Companies(conn);
                foreach (var p in req.Payments)
                    p.CardCompany = p.Method != "card" ? null
                        : companies.FirstOrDefault(c => string.Equals(c, p.CardCompany?.Trim(), StringComparison.OrdinalIgnoreCase))
                          ?? throw new HttpException(422, "choose the card company", "card_company_required");

                BillResponse result = null;
                Db.WithImmediate(conn, () =>
                {
                    var slip = conn.Rows(@"SELECT status, expires_at <= datetime('now'), held_name, sale_type, customer_id FROM slips WHERE id=@id",
                        r => new { Status = r.Str(0), Expired = r.Int(1) == 1, Held = r.Str(2) != null, Wholesale = r.Str(3) == "wholesale", Customer = r.Int(4) },
                        ("@id", req.SlipId))
                        .FirstOrDefault() ?? throw new HttpException(404, "slip not found");
                    if (slip.Status != "open" || slip.Expired) throw new HttpException(409, "slip is not open or has expired");

                    if (slip.Held) throw new HttpException(409, "this sale is on hold; resume it on the Sale screen", "slip_held");
                    if (req.Type == "wholesale" && !slip.Wholesale) throw new HttpException(422, "the slip is not a wholesale sale");

                    var lines = conn.Rows(@"
                        SELECT l.id,l.item_id,l.batch_id,l.qty,l.unit_price_cents,b.expiry_date,
                               COALESCE((SELECT allowed_discount_pct FROM item_prices WHERE item_id=l.item_id ORDER BY id DESC LIMIT 1),0)
                        FROM slip_lines l JOIN batches b ON b.id=l.batch_id
                        WHERE l.slip_id=@id ORDER BY l.id",
                        r => new
                        {
                            Id = r.Int(0), ItemId = r.Int(1), BatchId = r.Int(2), Qty = r.Int(3), Price = r.Num(4),
                            Expiry = r.Str(5), DiscountLimit = r.Num(6)
                        }, ("@id", req.SlipId));

                    if (lines.Any(l => string.CompareOrdinal(l.Expiry, Db.Today) < 0))
                        throw new HttpException(422, "expired batch");
                    long gross = lines.Sum(l => checked(l.Price * l.Qty));
                    // the counter may set, change or clear (0) the slip's customer before payment
                    int customerId = req.CustomerId ?? slip.Customer;
                    var customer = customerId > 0 ? CustomerHandler.ForBill(conn, customerId) : null;
                    long discount = req.DiscountType == "percent" ? gross * req.DiscountValue / 10000
                                  : req.DiscountType == "fixed" ? req.DiscountValue
                                  : req.DiscountType == "loyalty" ? Loyalty.Redeem(conn, customer, slip.Wholesale, req.DiscountValue, gross) : 0;
                    if (discount > gross) throw new HttpException(422, "discount is larger than the bill");
                    long net = gross - discount;
                    // owner, OQ-212: there is no Rs 0 bill; said before asking for payments or an approval
                    if (net == 0) throw new HttpException(409, "This bill comes to Rs 0 and cannot be saved", "zero_bill");
                    if (req.Payments.Count == 0) throw new HttpException(400, "payments required");

                    string reason = req.DiscountReason?.Trim();
                    if (discount > 0)
                    {
                        long fallback = Db.GetIntSetting(conn, "max_discount_pct_bps", 500);
                        long limit = lines.Min(l => l.DiscountLimit > 0 ? l.DiscountLimit : fallback);
                        if (discount * 10000 > limit * gross)
                        {
                            if (approver == null)
                                throw new HttpException(422, $"discount above {limit / 100m:0.##}% needs owner approval", "discount_override_required");
                            reason = $"{reason} [approved by {approver.Username}]".Trim();
                        }
                    }

                    long cash = req.Payments.Where(p => p.Method == "cash").Sum(p => p.AmountCents);
                    long other = req.Payments.Where(p => p.Method != "cash").Sum(p => p.AmountCents);
                    if (cash + other < net) throw new HttpException(422, "payment insufficient", "payment_insufficient");
                    if (other > net) throw new HttpException(422, "non-cash payment exceeds the amount due", "overpaid");
                    long change = cash + other - net;
                    long credit = req.Payments.Where(p => p.Method == "credit").Sum(p => p.AmountCents);
                    if (credit > 0) CustomerCredit.Require(conn, customer, credit, change);

                    // owner rule, 2026-12-30: no sale outside a shift, so every bill has an order number
                    var shift = conn.Scalar("SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL", ("@u", info.UserId))
                                ?? throw new HttpException(409, "open a shift before saving the bill", "shift_required");

                    // one sequence for the shop per local day; taken under the write lock, so no two counters share a number
                    string day = Db.Today;
                    long orderNo = conn.Long("SELECT COALESCE(MAX(order_no),0)+1 FROM bills WHERE order_date=@d", ("@d", day));

                    long billId = conn.Insert(@"
                        INSERT INTO bills(bill_no,slip_id,cashier_id,shift_id,type,status,gross_cents,discount_type,
                                          discount_value,discount_reason,net_cents,paid_cents,change_cents,paid_at,order_date,order_no)
                        VALUES('tmp-'||hex(randomblob(8)),@sl,@ca,@sh,@ty,'paid',@g,@dt,@dv,@dr,@n,@p,@c,datetime('now'),@od,@on)",
                        ("@sl", req.SlipId), ("@ca", info.UserId), ("@sh", shift), ("@g", gross),
                        ("@dt", discount == 0 ? "none" : req.DiscountType == "percent" ? "pct" : req.DiscountType == "loyalty" ? "loyalty" : "amount"),
                        ("@dv", discount == 0 ? 0 : req.DiscountValue), ("@dr", reason), ("@n", net), ("@p", cash + other), ("@c", change),
                        ("@ty", slip.Wholesale ? "wholesale" : "normal"), ("@od", day), ("@on", orderNo));
                    string billNo = $"BL{billId:D6}";
                    conn.Exec("UPDATE bills SET bill_no=@n WHERE id=@id", ("@n", billNo), ("@id", billId));

                    foreach (var l in lines)
                    {
                        conn.Exec(@"INSERT INTO bill_lines(bill_id,slip_line_id,item_id,batch_id,qty,unit_price_cents,line_total_cents)
                                    VALUES(@b,@s,@i,@ba,@q,@u,@t)",
                            ("@b", billId), ("@s", l.Id), ("@i", l.ItemId), ("@ba", l.BatchId), ("@q", l.Qty),
                            ("@u", l.Price), ("@t", l.Price * l.Qty));
                        if (conn.Exec("UPDATE batches SET remaining_qty=remaining_qty-@q WHERE id=@id AND remaining_qty>=@q",
                                ("@q", l.Qty), ("@id", l.BatchId)) != 1)
                            throw new HttpException(409, "insufficient stock");
                    }

                    foreach (var p in req.Payments)
                        conn.Exec("INSERT INTO bill_payments(bill_id,method,amount_cents,reference,card_last4,card_company) VALUES(@b,@m,@a,@r,@c,@co)",
                            ("@b", billId), ("@m", p.Method), ("@a", p.AmountCents), ("@r", p.Reference), ("@c", p.CardLast4), ("@co", p.CardCompany));

                    if (customer != null)
                    {
                        conn.Exec("UPDATE bills SET customer_id=@c WHERE id=@id", ("@c", customer.Id), ("@id", billId));
                        if (credit > 0) CustomerCredit.Add(conn, info.UserId, customer.Id, "bill", credit, billId: billId);
                        if (req.DiscountType == "loyalty" && discount > 0)
                            Loyalty.Add(conn, info.UserId, customer.Id, "redeem", -req.DiscountValue, billId);
                        if (!slip.Wholesale) Loyalty.Earn(conn, info.UserId, customer.Id, billId, net - credit);
                    }

                    SlipHandler.ReleaseReservations(conn, req.SlipId);
                    conn.Exec("UPDATE slips SET status='paid' WHERE id=@id", ("@id", req.SlipId));
                    Audit.Write(conn, info.UserId, "bill_create", "bill", billId,
                        after: new { bill_no = billNo, net_cents = net, discount_cents = discount, approved_by = approver?.Username, customer_id = customer?.Id });

                    result = new BillResponse
                    {
                        OrderNo = OrderNo(conn, billId),
                        Id = (int)billId, BillNo = billNo, Status = "paid", GrossCents = gross, NetCents = net,
                        ChangeCents = change, PaidAt = conn.Text("SELECT paid_at FROM bills WHERE id=@id", ("@id", billId))
                    };
                });
                return result;
            }
        }

        private static int? OrderNo(SQLiteConnection conn, long billId)
            => conn.Scalar("SELECT order_no FROM bills WHERE id=@id", ("@id", billId)) is object no ? Convert.ToInt32(no) : (int?)null;

        private static void Validate(CreateBillRequest req)
        {
            if (req.Payments == null) throw new HttpException(400, "payments required");
            if (!string.IsNullOrEmpty(req.Type) && req.Type != "normal" && req.Type != "retail" && req.Type != "wholesale")
                throw new HttpException(422, "only retail and wholesale bills are supported");
            if (string.IsNullOrEmpty(req.DiscountType) || req.DiscountType == "none") req.DiscountType = null;
            else if (req.DiscountType != "percent" && req.DiscountType != "fixed" && req.DiscountType != "loyalty") throw new HttpException(400, "unknown discount type");
            if (req.DiscountValue < 0 || (req.DiscountType == "percent" && req.DiscountValue > 10000))
                throw new HttpException(400, "invalid discount value");
            if (req.Payments.Any(p => p == null)) throw new HttpException(400, "a payment is empty");
            foreach (var p in req.Payments)
            {
                if (p.Method == null || !Methods.Contains(p.Method)) throw new HttpException(400, "unknown payment method");
                if (p.AmountCents <= 0 || p.AmountCents > 1_000_000_000_000) throw new HttpException(400, "invalid payment amount");
                if (p.CardLast4 != null && !Regex.IsMatch(p.CardLast4, "^[0-9]{4}$")) throw new HttpException(400, "card_last4 must be 4 digits");
                // never let a full card number be stored
                if (p.Method == "card" && p.Reference != null && Regex.IsMatch(p.Reference, @"(\d[ -]?){13}"))
                    throw new HttpException(400, "do not enter the card number; use the approval code", "card_number_rejected");
            }
        }

        /// <summary>SQL, true when every unit on the bill (alias b) has come back: nothing is left to dispense (OQ-180).</summary>
        internal const string ReturnedInFull = @"((SELECT COALESCE(SUM(l.qty),0) FROM credit_note_lines l JOIN credit_notes c ON c.id=l.credit_note_id
                                                  WHERE c.original_bill_id=b.id AND c.status<>'cancelled')
                                                 >= (SELECT COALESCE(SUM(qty),0) FROM bill_lines WHERE bill_id=b.id))";

        private static bool IsReturnedInFull(SQLiteConnection conn, int id)
            => conn.Long("SELECT " + ReturnedInFull + " FROM bills b WHERE b.id=@id", ("@id", id)) == 1;

        // ── POST /api/v1/bills/{id}/dispense ─────────────────────────────────
        public static object Dispense(RequestContext rc)
        {
            var info = rc.Auth("pharmacist", "owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                DispenseResponse result = null;
                Db.WithImmediate(conn, () =>
                {
                    string status = conn.Text("SELECT status FROM bills WHERE id=@id", ("@id", id))
                                    ?? throw new HttpException(404, "bill not found");
                    if (status != "paid") throw new HttpException(409, "bill not in paid state");
                    // everything returned: there is nothing left to hand out (a part return: OQ-180)
                    if (IsReturnedInFull(conn, id))
                        throw new HttpException(409, "everything on this bill was returned", "fully_returned");
                    conn.Exec("UPDATE bills SET status='dispensed',dispensed_at=datetime('now'),pharmacist_id=@p WHERE id=@id",
                        ("@p", info.UserId), ("@id", id));
                    Audit.Write(conn, info.UserId, "bill_dispense", "bill", id);
                    result = new DispenseResponse
                    {
                        Id = id, Status = "dispensed", PharmacistId = info.UserId,
                        DispensedAt = conn.Text("SELECT dispensed_at FROM bills WHERE id=@id", ("@id", id))
                    };
                });
                return result;
            }
        }

        // ── POST /api/v1/bills/{id}/cancel ───────────────────────────────────
        public static object Cancel(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            var req = rc.Required<BillCancelRequest>();
            if (string.IsNullOrWhiteSpace(req.Reason)) throw new HttpException(400, "reason required");

            using (var conn = Db.Open())
            {
                object result = null;
                Db.WithImmediate(conn, () =>
                {
                    var bill = conn.Rows("SELECT status, paid_at <= datetime('now','-24 hours'), net_cents, bill_no FROM bills WHERE id=@id",
                        r => new { Status = r.Str(0), TooOld = r.Int(1) == 1, Net = r.Num(2), No = r.Str(3) }, ("@id", id))
                        .FirstOrDefault() ?? throw new HttpException(404, "bill not found");
                    if (bill.Status == "cancelled") throw new HttpException(409, "bill already cancelled");
                    if (bill.TooOld) throw new HttpException(422, "cancel window elapsed", "cancel_window_elapsed");
                    if (conn.Long("SELECT COUNT(*) FROM credit_notes WHERE original_bill_id=@id AND status<>'cancelled'", ("@id", id)) > 0)
                        throw new HttpException(422, "items from this bill were already returned", "already_returned");

                    var lines = conn.Rows("SELECT item_id,batch_id,qty,unit_price_cents FROM bill_lines WHERE bill_id=@id",
                        r => new CreditLineRequest
                        {
                            ItemId = r.Int(0), BatchId = r.Int(1), Qty = r.Int(2), UnitPriceCents = r.Num(3), ReturnStock = req.ReturnToStock
                        }, ("@id", id));
                    var note = CreditNoteHandler.Issue(conn, info.UserId, id, req.Reason.Trim(), bill.Net, lines);

                    long reversed = CustomerCredit.Cancel(conn, info.UserId, id, note.Id);
                    Loyalty.Cancel(conn, info.UserId, id, note.Id);
                    conn.Exec("UPDATE bills SET status='cancelled' WHERE id=@id", ("@id", id));
                    Audit.Write(conn, info.UserId, "bill_cancel", "bill", id,
                        new { bill_no = bill.No, status = bill.Status, net_cents = bill.Net },
                        new { status = "cancelled", credit_note = note.CnNo, reason = req.Reason, returned_to_stock = req.ReturnToStock });
                    result = new { bill = new { id, status = "cancelled" }, credit_note = note, account_reversed_cents = reversed };
                });
                return result;
            }
        }

        // ── POST /api/v1/bills/{id}/reprint ──────────────────────────────────
        /// <summary>Called once a copy of the receipt has gone to the printer, for the exception report (US-31).</summary>
        public static object Reprinted(RequestContext rc)
        {
            var info = rc.Auth("cashier", "owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var billNo = conn.Text("SELECT bill_no FROM bills WHERE id=@id", ("@id", id))
                                 ?? throw new HttpException(404, "bill not found");
                    Audit.Write(conn, info.UserId, "bill_reprint", "bill", id, after: new { bill_no = billNo });
                });
                return new { id };
            }
        }

        // ── GET /api/v1/bills/{id} and ?bill_no= ─────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("cashier", "pharmacist", "owner");
            using (var conn = Db.Open()) return Load(conn, rc.RouteId());
        }

        public static object Find(RequestContext rc)
        {
            rc.Auth("cashier", "pharmacist", "owner");
            using (var conn = Db.Open())
            {
                if (rc.Request.QueryString["order_no"] != null) return ByOrder(conn, rc);
                if (rc.Request.QueryString["slip_id"] != null)     // did a save that got no answer go through?
                    return Load(conn, Convert.ToInt32(conn.Scalar("SELECT id FROM bills WHERE slip_id=@s", ("@s", rc.Q("slip_id")))
                                      ?? throw new HttpException(404, "no bill for this slip")));
                if (rc.Request.QueryString["bill_no"] == null) return List(conn, rc);
                var id = conn.Scalar("SELECT id FROM bills WHERE bill_no=@n COLLATE NOCASE", ("@n", rc.Q("bill_no").Trim()))
                         ?? throw new HttpException(404, "bill not found");
                return Load(conn, Convert.ToInt32(id));
            }
        }

        // ── GET /api/v1/bills?order_no=&date= ────────────────────────────────
        /// <summary>Order numbers start again each day, so a day goes with them; today if not given.</summary>
        private static object ByOrder(SQLiteConnection conn, RequestContext rc)
        {
            string date = rc.Q("date").Trim();
            if (date == "") date = Db.Today;
            if (!GrnHandler.IsDate(date)) throw new HttpException(400, "date must be yyyy-MM-dd");
            if (!int.TryParse(rc.Q("order_no").Trim(), out int order)) throw new HttpException(400, "order_no must be a number");
            var id = conn.Scalar("SELECT id FROM bills WHERE order_date=@d AND order_no=@n", ("@d", date), ("@n", order))
                     ?? throw new HttpException(404, $"no order {order} on {date}");
            return Load(conn, Convert.ToInt32(id));
        }

        // ── GET /api/v1/bills?from=&to=&status=&q= ───────────────────────────
        private static object List(SQLiteConnection conn, RequestContext rc)
        {
            string from = rc.Q("from"), to = rc.Q("to"), status = rc.Q("status"), q = rc.Q("q").Trim();
            if (from == "") from = Db.Today;
            if (to == "") to = from;
            if (!GrnHandler.IsDate(from) || !GrnHandler.IsDate(to)) throw new HttpException(400, "from and to must be yyyy-MM-dd");
            if (status != "" && status != "paid" && status != "dispensed" && status != "cancelled")
                throw new HttpException(400, "unknown status");

            // the paid_at bounds only let the index be used. Past the year 9999 date() gives NULL; '~' sorts after any date
            const string where = @" WHERE b.paid_at >= date(@from,'-1 day') AND b.paid_at < COALESCE(date(@to,'+2 day'),'~')
                                    AND date(b.paid_at,'localtime') BETWEEN @from AND @to
                                    AND (@q='' OR b.bill_no LIKE '%' || @q || '%') ";
            var p = new (string, object)[] { ("@from", from), ("@to", to), ("@q", q), ("@status", status) };

            // a paid bill that came back in full is not waiting to be dispensed: counted apart, so "all" still holds it
            const string queue = "CASE WHEN b.status='paid' AND " + ReturnedInFull + " THEN 'returned' ELSE b.status END";
            var counts = conn.Rows("SELECT " + queue + ", COUNT(*) FROM bills b" + where + "GROUP BY 1",
                r => new { Status = r.Str(0), Count = r.Int(1) }, p).ToDictionary(x => x.Status, x => x.Count);
            var rows = conn.Rows(@"SELECT b.id, b.bill_no, b.status, b.paid_at, b.net_cents, u.display_name,
                                          (SELECT SUM(qty) FROM bill_lines WHERE bill_id=b.id),
                                          (SELECT GROUP_CONCAT(DISTINCT method) FROM bill_payments WHERE bill_id=b.id),
                                          b.order_no, b.type
                                   FROM bills b JOIN users u ON u.id=b.cashier_id" + where +
                                 "AND (@status='' OR " + queue + "=@status) ORDER BY b.id DESC LIMIT 200",
                r => new BillRow
                {
                    Id = r.Int(0), BillNo = r.Str(1), Status = r.Str(2), PaidAt = r.Str(3), NetCents = r.Num(4),
                    Cashier = r.Str(5), Units = r.Int(6), Methods = r.Str(7), OrderNo = r.IsDBNull(8) ? (int?)null : r.Int(8), Type = r.Str(9)
                }, p);
            return new BillListResponse { Bills = rows, Counts = counts };
        }

        private static BillDetail Load(SQLiteConnection conn, int id)
        {
            var bill = conn.Rows(@"
                SELECT b.id,b.bill_no,b.status,b.gross_cents,b.net_cents,b.paid_at,b.change_cents,b.discount_reason,u.display_name,b.dispensed_at,b.type,s.buyer_name
                FROM bills b JOIN users u ON u.id=b.cashier_id JOIN slips s ON s.id=b.slip_id WHERE b.id=@id",
                r => new BillDetail
                {
                    Id = r.Int(0), BillNo = r.Str(1), Status = r.Str(2), GrossCents = r.Num(3), NetCents = r.Num(4),
                    PaidAt = r.Str(5), ChangeCents = r.Num(6), DiscountReason = r.Str(7), Cashier = r.Str(8), DispensedAt = r.Str(9), Type = r.Str(10), BuyerName = r.Str(11)
                }, ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "bill not found");
            bill.DiscountCents = bill.GrossCents - bill.NetCents;
            bill.ReturnedInFull = IsReturnedInFull(conn, id);
            bill.FullyReturned = ClaimHandler.FullyReturned(conn, id);
            bill.PrescriptionDeleted = conn.Long(@"SELECT COUNT(*) FROM bills b JOIN slips s ON s.id=b.slip_id JOIN prescriptions p ON p.id=s.prescription_id
                                                       WHERE b.id=@id AND p.deleted_at IS NOT NULL", ("@id", id)) > 0;
            bill.OrderNo = OrderNo(conn, id);
            bill.Shop = SettingsHandler.ShopDetails(conn);
            bill.ReceiptHeader = Db.GetSetting(conn, "receipt_header");     // cashiers cannot read settings directly
            bill.ReceiptFooter = Db.GetSetting(conn, "receipt_footer");
            if (conn.Scalar("SELECT customer_id FROM bills WHERE id=@id", ("@id", id)) is object customer)
            {
                bill.CustomerId = Convert.ToInt32(customer);
                if (Db.GetSetting(conn, "receipt_show_customer") == "1") bill.CustomerName = CustomerHandler.Name(conn, bill.CustomerId.Value);
            }
            bill.Lines = conn.Rows(@"
                SELECT l.item_id,l.batch_id,i.name,b.batch_no,b.expiry_date,l.qty,l.unit_price_cents,l.line_total_cents,l.id
                FROM bill_lines l JOIN items i ON i.id=l.item_id JOIN batches b ON b.id=l.batch_id
                WHERE l.bill_id=@id ORDER BY l.id",
                r => new BillLineDto
                {
                    ItemId = r.Int(0), BatchId = r.Int(1), Name = r.Str(2), BatchNo = r.Str(3), ExpiryDate = r.Str(4),
                    Qty = r.Int(5), UnitPriceCents = r.Num(6), LineTotalCents = r.Num(7), Id = r.Int(8)
                }, ("@id", id));
            foreach (var l in bill.Lines) l.MrpCents = PrintedRetail.Unit(conn, l.BatchId, bill.PaidAt);
            bill.Payments = conn.Rows("SELECT method,amount_cents,card_company FROM bill_payments WHERE bill_id=@id ORDER BY id",
                r => new PaymentRequest { Method = r.Str(0), AmountCents = r.Num(1), CardCompany = r.Str(2) }, ("@id", id));
            return bill;
        }
    }
}
