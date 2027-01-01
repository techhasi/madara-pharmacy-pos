using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Text;
using Madara.Service.Messaging;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>The message outbox and the end-of-day summary for the owner (US-40).</summary>
    public static class MessageHandler
    {
        private const int MaxBody = 1000, ListSize = 500;

        // ── GET /api/v1/messages?status= ─────────────────────────────────────
        public static object List(RequestContext rc)
        {
            rc.Auth("owner");
            string status = rc.Q("status");
            using (var conn = Db.Open())
                return new MessageList
                {
                    Provider = Outbox.Provider?.Name,
                    OwnerPhoneSet = Db.GetSetting(conn, "owner_phone") != "",
                    Messages = conn.Rows(@"SELECT id, channel, kind, customer_id, phone_enc, body_enc, status, attempts, last_error, created_at, sent_at
                                           FROM outbox_messages WHERE @s='' OR status=@s ORDER BY id DESC LIMIT " + ListSize,
                        r => new MessageDto
                        {
                            Id = r.Int(0), Channel = r.Str(1), Kind = r.Str(2), CustomerId = r.IsDBNull(3) ? (int?)null : r.Int(3),
                            Phone = Crypto.Decrypt((byte[])r.GetValue(4)), Body = Crypto.Decrypt((byte[])r.GetValue(5)),
                            Status = r.Str(6), Attempts = r.Int(7), LastError = r.Str(8), CreatedAt = r.Str(9), SentAt = r.Str(10)
                        }, ("@s", status))
                };
        }

        /// <summary>Digits only with a leading 94 turned into 0, or null when it cannot be a phone number.</summary>
        internal static string Normalise(string phone)
        {
            phone = (phone ?? "").Trim();
            if (phone.Any(c => (c < '0' || c > '9') && " +-()".IndexOf(c) < 0)) return null;
            string digits = new string(phone.Where(c => c >= '0' && c <= '9').ToArray());
            if (digits.StartsWith("94") && digits.Length == 11) digits = "0" + digits.Substring(2);
            return digits.Length >= 9 && digits.Length <= 15 ? digits : null;
        }

        /// <summary>Promotions and refill reminders need that consent; other messages only an existing customer.</summary>
        internal static bool Consents(SQLiteConnection conn, int customerId, string kind)
        {
            string column = kind == "promotion" ? "consent_promo" : kind == "refill" ? "consent_refill" : "1";
            return conn.Long($"SELECT COUNT(*) FROM customers WHERE id=@id AND phone_enc IS NOT NULL AND {column}=1", ("@id", customerId)) == 1
                   && !(kind == "promotion" && OptedOutOfOffers(conn, customerId));
        }

        /// <summary>
        /// The hook for a customer's own opt-out of offers, asked before a promotional message is queued and again before
        /// it is sent. How a customer stops offers is not decided (OQ-383); until then the consent tick is the only record.
        /// </summary>
        private static bool OptedOutOfOffers(SQLiteConnection conn, int customerId) => false;

        private static string PhoneOf(SQLiteConnection conn, int customerId)
        {
            var row = conn.Rows("SELECT phone_enc FROM customers WHERE id=@id",
                r => r.IsDBNull(0) ? null : Crypto.Decrypt((byte[])r.GetValue(0)), ("@id", customerId));
            if (row.Count == 0) throw new HttpException(404, "customer not found");
            return row[0];
        }

        // ── POST /api/v1/messages ────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<MessageRequest>();
            string channel = req.Channel ?? "sms", kind = req.Kind ?? "message", body = req.Body?.Trim() ?? "";
            if (channel != "sms" && channel != "whatsapp") throw new HttpException(400, "choose sms or whatsapp");
            if (kind != "message" && kind != "promotion" && kind != "refill") throw new HttpException(400, "unknown kind of message");
            if (body == "") throw new HttpException(400, "type the message");
            if (body.Length > MaxBody) throw new HttpException(400, $"the message is too long ({MaxBody} letters at most)");

            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    int? customer = req.CustomerId;
                    string phone = Normalise(customer == null ? req.Phone : PhoneOf(conn, customer.Value));
                    if (phone == null) throw new HttpException(400, customer == null ? "enter a valid phone number" : "this customer has no phone number");
                    if (kind == "promotion" && channel == "sms" && Db.GetSetting(conn, "sms_sender_id_promo") == "")
                        throw new HttpException(400, "set the sender ID for offers in Settings > SMS (Bloomwire) before sending offers", "no_offers_sender");
                    if (kind != "message")
                    {
                        // a number typed by hand still has to belong to a customer who agreed
                        if (customer == null)
                            customer = conn.Rows("SELECT id, phone_enc FROM customers WHERE phone_enc IS NOT NULL",
                                    r => new { Id = r.Int(0), Phone = (byte[])r.GetValue(1) })
                                .Where(c => Normalise(Crypto.Decrypt(c.Phone)) == phone && Consents(conn, c.Id, kind))
                                .Select(c => (int?)c.Id).FirstOrDefault();
                        if (customer == null || !Consents(conn, customer.Value, kind))
                            throw new HttpException(400, kind == "promotion"
                                ? "no customer with this number has agreed to promotions"
                                : "no customer with this number has agreed to refill reminders");
                    }
                    id = Insert(conn, channel, kind, customer, phone, body, null, info.UserId);
                });
                return new { id };
            }
        }

        private static long Insert(SQLiteConnection conn, string channel, string kind, int? customer, string phone, string body, string forDate, int? by)
        {
            long id = conn.Insert(@"INSERT INTO outbox_messages(channel,kind,customer_id,phone_enc,body_enc,for_date,created_by)
                                    VALUES(@c,@k,@cu,@p,@b,@d,@u)",
                ("@c", channel), ("@k", kind), ("@cu", customer), ("@p", Crypto.Encrypt(phone)), ("@b", Crypto.Encrypt(body)), ("@d", forDate), ("@u", by));
            Audit.Write(conn, by, "message_queued", "message", id, after: new { channel, kind });
            return id;
        }

        // ── POST /api/v1/messages/{id}/cancel and /retry ─────────────────────
        public static object Cancel(RequestContext rc)
            => Change(rc, "cancelled", "'queued','failed'", "message_cancelled", "only a message still waiting can be cancelled");

        public static object Retry(RequestContext rc)
            => Change(rc, "queued", "'failed'", "message_retry", "only a failed message can be tried again");

        private static object Change(RequestContext rc, string to, string from, string audit, string refused)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    if (conn.Long("SELECT COUNT(*) FROM outbox_messages WHERE id=@id", ("@id", id)) == 0) throw new HttpException(404, "message not found");
                    if (conn.Exec($@"UPDATE outbox_messages SET status=@s, next_attempt_at=NULL,
                                       attempts=CASE WHEN @s='queued' THEN 0 ELSE attempts END
                                     WHERE id=@id AND status IN ({from})", ("@s", to), ("@id", id)) == 0)
                        throw new HttpException(409, refused);
                    Audit.Write(conn, info.UserId, audit, "message", id, after: new { status = to });
                });
                return new { id, status = to };
            }
        }

        // ── GET /api/v1/reports/closing-message?date= ────────────────────────
        public static object Closing(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open()) return Summary(conn, Date(rc));
        }

        // ── POST /api/v1/reports/closing-message/send?date= ───────────────────
        public static object SendClosing(RequestContext rc)
        {
            var info = rc.Auth("owner");
            string date = Date(rc);
            using (var conn = Db.Open())
            {
                if (Normalise(Db.GetSetting(conn, "owner_phone")) == null)
                    throw new HttpException(409, "set the owner's mobile number in Settings first");
                return new { id = QueueClosing(conn, date, info.UserId) };
            }
        }

        private static string Date(RequestContext rc)
        {
            string date = rc.Q("date").Trim();
            if (date == "") return Db.Today;
            if (!GrnHandler.IsDate(date)) throw new HttpException(400, "date must be yyyy-MM-dd");
            return date;
        }

        /// <summary>
        /// Called when the last open shift closes. A day is the one a shift was opened on, and every day is queued that had
        /// a shift closed since there was last no shift open. A problem here is logged and never stops the shift from closing.
        /// </summary>
        internal static void QueueClosingFor(SQLiteConnection conn, long shiftId)
        {
            try
            {
                if (Normalise(Db.GetSetting(conn, "owner_phone")) == null) return;
                // walk back through the shifts that overlap one another; shift times are written in two formats
                double start = Convert.ToDouble(conn.Scalar("SELECT julianday(opened_at) FROM shifts WHERE id=@id", ("@id", shiftId)));
                while (true)
                {
                    double earliest = Convert.ToDouble(conn.Scalar(
                        "SELECT COALESCE(MIN(julianday(opened_at)),@s) FROM shifts WHERE julianday(closed_at)>@s", ("@s", start)));
                    if (earliest >= start) break;
                    start = earliest;
                }
                var days = conn.Rows(@"SELECT DISTINCT date(opened_at,'localtime') FROM shifts
                                       WHERE id=@id OR julianday(closed_at)>@s ORDER BY 1",
                    r => r.Str(0), ("@id", shiftId), ("@s", start));
                foreach (var day in days) QueueClosing(conn, day, null);
            }
            catch (Exception ex) { Logger.Error("closing message: " + ex.Message); }
        }

        /// <summary>One waiting message per day: a later shift close replaces the figures of one not yet sent.</summary>
        private static long QueueClosing(SQLiteConnection conn, string date, int? by)
        {
            long id = 0;
            Db.WithImmediate(conn, () =>
            {
                string phone = Normalise(Db.GetSetting(conn, "owner_phone"));
                string body = Summary(conn, date).Text;
                // one held for the owner's word is left as it is
                var waiting = conn.Scalar(@"SELECT id FROM outbox_messages WHERE kind='closing' AND for_date=@d AND status='queued'
                                              AND COALESCE(next_attempt_at,'')<>@h", ("@d", date), ("@h", Outbox.Held));
                if (waiting == null) { id = Insert(conn, "sms", "closing", null, phone, body, date, by); return; }
                id = Convert.ToInt64(waiting);
                conn.Exec("UPDATE outbox_messages SET phone_enc=@p, body_enc=@b, attempts=0, next_attempt_at=NULL, last_error=NULL WHERE id=@id",
                    ("@p", Crypto.Encrypt(phone)), ("@b", Crypto.Encrypt(body)), ("@id", id));
                Audit.Write(conn, by, "message_updated", "message", id, after: new { kind = "closing", date });
            });
            return id;
        }

        /// <summary>
        /// The day is the shifts opened on that date, as for the drawer figures, so sales after midnight stay with their
        /// shift. A return counts for the shift open when it was made, or else for its own date.
        /// </summary>
        internal static ClosingMessageDto Summary(SQLiteConnection conn, string date)
        {
            var p = new (string, object)[] { ("@d", date) };
            var d = new ClosingMessageDto { Date = date };
            // nothing belonging to a day can be earlier than this, which lets the index skip the older rows
            const string Bills = @"b.paid_at >= date(@d,'-1 day') AND COALESCE((SELECT date(s.opened_at,'localtime') FROM shifts s WHERE s.id=b.shift_id),
                                                              date(b.paid_at,'localtime'))=@d";
            var sales = conn.Rows(@"SELECT COUNT(*), COALESCE(SUM(net_cents),0),
                                           COALESCE(SUM(status='cancelled'),0), COALESCE(SUM(CASE WHEN status='cancelled' THEN net_cents END),0)
                                    FROM bills b WHERE " + Bills,
                r => new[] { r.Num(0), r.Num(1), r.Num(2), r.Num(3) }, p)[0];
            d.Bills = (int)sales[0];
            d.SalesCents = sales[1];
            d.CancelledBills = (int)sales[2];
            d.CancelledCents = sales[3];
            // shift times are written in two formats, so they are compared as julian days
            d.ReturnsCents = conn.Long(@"SELECT COALESCE(SUM(c.total_cents),0) FROM credit_notes c
                WHERE c.status<>'cancelled' AND c.issued_at >= date(@d,'-1 day') AND COALESCE(
                    (SELECT date(s.opened_at,'localtime') FROM shifts s
                     WHERE julianday(c.issued_at) >= julianday(s.opened_at)
                       AND (s.closed_at IS NULL OR julianday(c.issued_at) < julianday(s.closed_at, '+1 second'))
                     ORDER BY julianday(s.opened_at) DESC LIMIT 1),
                    date(c.issued_at,'localtime'))=@d", p);
            d.Methods = conn.Rows(@"
                SELECT p.method, SUM(p.amount_cents)
                     - CASE WHEN p.method='cash' THEN
                         COALESCE((SELECT SUM(b.change_cents) FROM bills b WHERE " + Bills + @"),0) ELSE 0 END
                FROM bill_payments p JOIN bills b ON b.id=p.bill_id
                WHERE " + Bills + " GROUP BY p.method ORDER BY 2 DESC",
                r => new NamedAmount { Name = r.Str(0), Value = r.Num(1) }, p);
            var cash = conn.Rows(@"SELECT COALESCE(SUM(expected_cash_cents),0), COALESCE(SUM(counted_cash_cents),0), COALESCE(SUM(closed_at IS NULL),0)
                                   FROM shifts WHERE date(opened_at,'localtime')=@d",
                r => new[] { r.Num(0), r.Num(1), r.Num(2) }, p)[0];
            d.ExpectedCashCents = cash[0];
            d.CountedCashCents = cash[1];
            d.OpenShifts = (int)cash[2];

            var text = new StringBuilder();
            text.AppendLine($"{Db.GetSetting(conn, "shop_name", "Madara Pharmacy")} {date}");
            text.AppendLine($"Sales Rs {Money.Format(d.SalesCents)} ({d.Bills} bill{(d.Bills == 1 ? "" : "s")})");
            foreach (var m in d.Methods) text.AppendLine($"  {m.Name} {Money.Format(m.Value)}");
            text.AppendLine($"Returns Rs {Money.Format(d.ReturnsCents)}");
            text.AppendLine($"Cancelled {d.CancelledBills} (Rs {Money.Format(d.CancelledCents)})");
            text.AppendLine($"Drawer expected Rs {Money.Format(d.ExpectedCashCents)}");
            text.AppendLine($"Drawer counted Rs {Money.Format(d.CountedCashCents)}");
            text.Append($"Difference Rs {Money.Format(d.CountedCashCents - d.ExpectedCashCents)}");
            if (d.OpenShifts > 0) text.Append($"\r\n{d.OpenShifts} shift(s) still open, not in the drawer figures");
            d.Text = text.ToString();
            return d;
        }
    }
}
