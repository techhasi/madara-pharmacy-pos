using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Service.Handlers
{
    /// <summary>What a bill needs to know about its customer.</summary>
    internal class CustomerRecord
    {
        public int Id;
        public bool Active, ConsentHistory, CreditAllowed;
        public long LimitCents;
    }

    internal static class CustomerRoutes
    {
        internal static void Register(Router r)
        {
            r.Add("GET", "/api/v1/customers/search", CustomerHandler.Search);
            r.Add("POST", "/api/v1/customers", CustomerHandler.Create, 201);
            r.Add("GET", @"/api/v1/customers/(?<id>\d+)", CustomerHandler.Get);
            r.Add("PUT", @"/api/v1/customers/(?<id>\d+)", CustomerHandler.Update);
            r.Add("POST", @"/api/v1/customers/(?<id>\d+)/anonymise", CustomerHandler.Anonymise);
            r.Add("GET", @"/api/v1/customers/(?<id>\d+)/history", CustomerHandler.History);
            r.Add("GET", @"/api/v1/customers/(?<id>\d+)/statement", CustomerHandler.Statement);
            r.Add("POST", @"/api/v1/customers/(?<id>\d+)/payments", CustomerHandler.Pay, 201);
            r.Add("POST", @"/api/v1/customers/(?<id>\d+)/loyalty/redeem-preview", CustomerHandler.RedeemPreview);
            r.Add("POST", @"/api/v1/credit-notes/(?<id>\d+)/apply-to-account", CreditNoteHandler.ApplyToAccount);
        }
    }

    /// <summary>
    /// Customers (US-20 to US-24). Name, phone, date of birth and address are only ever stored encrypted, and are
    /// never written to the audit log.
    /// </summary>
    public static class CustomerHandler
    {
        private static readonly string[] Everyone = { "assistant", "preparer", "cashier", "pharmacist", "owner" };
        private static readonly string[] Recorders = { "assistant", "cashier", "pharmacist", "owner" };
        private static readonly string[] MoneyRoles = { "cashier", "pharmacist", "owner" };
        private const string Removed = "Removed customer";

        /// <summary>Digits only, with the country code 94 written as the leading 0.</summary>
        public static string NormalisePhone(string phone)
        {
            string digits = new string((phone ?? "").Where(c => c >= '0' && c <= '9').ToArray());
            return digits.Length >= 11 && digits.StartsWith("94") ? "0" + digits.Substring(2) : digits;
        }

        /// <summary>The customer to put on a slip or bill; refused without history consent or once deactivated.</summary>
        internal static CustomerRecord ForBill(SQLiteConnection conn, int id)
        {
            var c = Record(conn, id);
            if (!c.Active) throw new HttpException(400, "this customer is no longer active", "customer_inactive");
            if (!c.ConsentHistory)
                throw new HttpException(400, "the customer has not agreed to a purchase history, so cannot be put on a bill", "no_consent");
            return c;
        }

        private static CustomerRecord Record(SQLiteConnection conn, int id)
            => conn.Rows("SELECT id,active,consent_history,credit_allowed,credit_limit_cents FROM customers WHERE id=@id",
                r => new CustomerRecord { Id = r.Int(0), Active = r.Int(1) == 1, ConsentHistory = r.Int(2) == 1, CreditAllowed = r.Int(3) == 1, LimitCents = r.Num(4) },
                ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "customer not found");

        internal static string Name(SQLiteConnection conn, int id)
            => conn.Rows("SELECT name_enc FROM customers WHERE id=@id", r => Plain(r, 0), ("@id", id)).FirstOrDefault();

        private static string Plain(System.Data.IDataRecord r, int i) => r.IsDBNull(i) ? null : Crypto.Decrypt((byte[])r.GetValue(i));

        // ── GET /api/v1/customers/search?q=&all=&accounts= ───────────────────
        /// <summary>A phone number finds exact matches, anything else names that contain it.</summary>
        public static object Search(RequestContext rc)
        {
            var info = rc.Auth(Everyone);
            string q = rc.Q("q").Trim();
            bool accounts = rc.QBool("accounts");
            bool all = rc.QBool("all") || accounts;             // the lookup at a counter leaves out the deactivated
            if (accounts && !info.HasRole(MoneyRoles)) throw new HttpException(403, "forbidden");
            int limit = Math.Max(1, Math.Min(500, rc.QInt("limit", 200)));
            bool phone = q.Length > 0 && Regex.IsMatch(q, @"^[0-9+ ()\-]+$") && NormalisePhone(q).Length >= 7;

            using (var conn = Db.Open())
            {
                string where = " WHERE (@all=1 OR active=1)";
                if (phone) where += " AND phone_hash=@h";
                if (accounts) where += " AND (credit_allowed=1 OR (SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger l WHERE l.customer_id=customers.id) <> 0)";
                // names are encrypted, so a name search reads them all (planned for up to 20,000, OQ-130)
                var rows = conn.Rows("SELECT id,name_enc FROM customers" + where, r => (Id: r.Int(0), Blob: (byte[])r.GetValue(1)),
                    ("@all", all ? 1 : 0), ("@h", phone ? Crypto.PhoneHash(NormalisePhone(q)) : null));
                var names = Crypto.DecryptAll(rows.Select(r => r.Blob).ToList());
                var found = rows.Select((r, i) => (r.Id, Name: names[i]))
                    .Where(c => phone || q == "" || CultureInfo.InvariantCulture.CompareInfo.IndexOf(c.Name, q, CompareOptions.IgnoreCase) >= 0)
                    .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id).ToList();
                var result = new CustomerListResponse { Total = found.Count, Customers = found.Take(limit).Select(c => Load(conn, c.Id, info)).ToList() };
                if (accounts)
                {
                    // QP-8: "+" keeps SQLite on the payment method; most bills have no customer, so that index is far wider
                    var none = conn.Rows(@"SELECT COALESCE(SUM(p.amount_cents),0), COUNT(DISTINCT b.id) FROM bill_payments p
                                           JOIN bills b ON b.id=p.bill_id WHERE p.method='credit' AND +b.customer_id IS NULL AND b.status<>'cancelled'",
                        r => (Cents: r.Num(0), Bills: r.Int(1)))[0];
                    result.NoAccountCents = none.Cents;
                    result.NoAccountBills = none.Bills;
                }
                return result;
            }
        }

        private static CustomerDto Load(SQLiteConnection conn, int id, TokenInfo info)
        {
            var c = conn.Rows(@"SELECT name_enc,phone_enc,dob_enc,address_enc,consent_history,consent_refill,consent_promo,
                                       active,anonymised_at,tier,credit_allowed,credit_limit_cents FROM customers WHERE id=@id",
                r => new CustomerDto
                {
                    Id = id, Name = Plain(r, 0), Phone = Plain(r, 1), Dob = Plain(r, 2), Address = Plain(r, 3),
                    ConsentHistory = r.Int(4) == 1, ConsentRefill = r.Int(5) == 1, ConsentPromo = r.Int(6) == 1,
                    Active = r.Int(7) == 1, Anonymised = !r.IsDBNull(8), Tier = r.Str(9), CreditAllowed = r.Int(10) == 1, CreditLimitCents = r.Num(11)
                }, ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "customer not found");
            if (info.HasRole(MoneyRoles))
            {
                c.BalanceCents = CustomerCredit.Balance(conn, id);
                c.Points = Loyalty.Balance(conn, id);
                c.PointValueCents = Loyalty.PointValue(conn);
            }
            else
            {
                c.CreditAllowed = false;
                c.CreditLimitCents = 0;
            }
            if (!info.HasRole(Recorders)) c.Dob = c.Address = null;
            return c;
        }

        public static object Get(RequestContext rc)
        {
            var info = rc.Auth(Everyone);
            using (var conn = Db.Open()) return Load(conn, rc.RouteId(), info);
        }

        // ── POST /api/v1/customers and PUT /api/v1/customers/{id} ────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth(Recorders);
            var req = rc.Required<CustomerRequest>();
            if (string.IsNullOrWhiteSpace(req.Name)) throw new HttpException(400, "name required");
            if (req.ConsentHistory != true && req.ConsentRefill != true && req.ConsentPromo != true)
                throw new HttpException(400, "ask the customer and tick what they agree to", "consent_required");
            using (var conn = Db.Open())
            {
                long id = 0;
                bool restored = false;
                Db.WithImmediate(conn, () =>
                {
                    id = RemovedEarlier(conn, req);
                    if (id != 0)
                    {
                        if (!info.HasRole("owner")) throw new HttpException(409, "this customer was removed; the owner can add them again", "customer_inactive");
                        restored = true;
                        // a box left blank on the New customer form keeps what was stored
                        if (string.IsNullOrWhiteSpace(req.Dob)) req.Dob = null;
                        if (string.IsNullOrWhiteSpace(req.Address)) req.Address = null;
                        // money is never lent again by accident: the owner switches pay later on in Owner settings
                        req.CreditAllowed = null;
                        conn.Exec("UPDATE customers SET active=1, credit_allowed=0 WHERE id=@id", ("@id", id));
                        Audit.Write(conn, info.UserId, "customer_restore", "customer", id);
                        Save(conn, info, (int)id, req, created: false);
                        return;
                    }
                    id = conn.Insert("INSERT INTO customers(name_enc) VALUES(@n)", ("@n", Crypto.Encrypt(req.Name.Trim())));
                    Save(conn, info, (int)id, req, created: true);
                });
                var customer = Load(conn, (int)id, info);
                customer.Restored = restored;
                return customer;
            }
        }

        /// <summary>A removed customer with this telephone and name, or 0. Without a telephone nobody is matched.</summary>
        private static long RemovedEarlier(SQLiteConnection conn, CustomerRequest req)
        {
            string digits = NormalisePhone(req.Phone?.Trim() ?? "");
            if (digits.Length < 7) return 0;
            return conn.Rows("SELECT id, name_enc FROM customers WHERE phone_hash=@h AND active=0 AND anonymised_at IS NULL ORDER BY id DESC",
                       r => new { Id = r.Num(0), Name = Plain(r, 1) }, ("@h", Crypto.PhoneHash(digits)))
                       .FirstOrDefault(c => string.Equals(c.Name, req.Name.Trim(), StringComparison.OrdinalIgnoreCase))?.Id ?? 0;
        }

        public static object Update(RequestContext rc)
        {
            var info = rc.Auth(Recorders);
            int id = rc.RouteId();
            var req = rc.Required<CustomerRequest>();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    Record(conn, id);
                    if (conn.Scalar("SELECT anonymised_at FROM customers WHERE id=@id", ("@id", id)) != null)
                        throw new HttpException(409, "this customer was removed", "anonymised");
                    Save(conn, info, id, req, created: false);
                });
                return Load(conn, id, info);
            }
        }

        private static void Save(SQLiteConnection conn, TokenInfo info, int id, CustomerRequest req, bool created)
        {
            bool ownerFields = req.CreditAllowed != null || req.CreditLimitCents != null || req.Tier != null || req.Active != null;
            if (ownerFields && !info.HasRole("owner")) throw new HttpException(403, "only the owner can change pay later, the tier or deactivate");

            var changed = new List<string>();
            void Set(string column, object value, string field)
            {
                conn.Exec($"UPDATE customers SET {column}=@v WHERE id=@id", ("@v", value), ("@id", id));
                if (!changed.Contains(field)) changed.Add(field);
            }
            if (req.Name != null)
            {
                string name = req.Name.Trim();
                if (name.Length == 0 || name.Length > 80) throw new HttpException(400, "the name must be 1 to 80 characters");
                Set("name_enc", Crypto.Encrypt(name), "name");
            }
            if (req.Phone != null)
            {
                string phone = req.Phone.Trim(), digits = NormalisePhone(phone);
                if (phone.Length > 0 && (!Regex.IsMatch(phone, @"^[0-9+ ()\-]{7,20}$") || digits.Length < 7 || digits.Length > 15))
                    throw new HttpException(400, "enter a telephone number of 7 to 15 digits");
                Set("phone_enc", phone == "" ? null : Crypto.Encrypt(phone), "phone");
                Set("phone_hash", phone == "" ? null : Crypto.PhoneHash(digits), "phone");
            }
            if (req.Dob != null)
            {
                string dob = req.Dob.Trim();
                if (dob != "" && (!GrnHandler.IsDate(dob) || string.CompareOrdinal(dob, Db.Today) > 0))
                    throw new HttpException(400, "date of birth must be yyyy-MM-dd and not in the future");
                Set("dob_enc", dob == "" ? null : Crypto.Encrypt(dob), "dob");
            }
            if (req.Address != null)
            {
                string address = req.Address.Trim();
                if (address.Length > 200) throw new HttpException(400, "the address can be up to 200 characters");
                Set("address_enc", address == "" ? null : Crypto.Encrypt(address), "address");
            }
            foreach (var (column, value) in new[] { ("consent_history", req.ConsentHistory), ("consent_refill", req.ConsentRefill), ("consent_promo", req.ConsentPromo) })
            {
                if (value == null || conn.Long($"SELECT {column} FROM customers WHERE id=@id", ("@id", id)) == (value.Value ? 1 : 0)) continue;
                // when and by whom each choice was last made
                conn.Exec($"UPDATE customers SET {column}=@v, {column}_at=datetime('now'), consent_by=@u WHERE id=@id",
                    ("@v", value.Value ? 1 : 0), ("@u", info.UserId), ("@id", id));
                changed.Add(column);
            }
            if (req.Tier != null)
            {
                if (!new[] { "standard", "silver", "gold", "preferred" }.Contains(req.Tier)) throw new HttpException(400, "unknown tier");
                Set("tier", req.Tier, "tier");
            }
            if (req.Active != null) Set("active", req.Active.Value ? 1 : 0, "active");
            if (req.CreditLimitCents != null)
            {
                if (req.CreditLimitCents < 0 || req.CreditLimitCents > 1_000_000_000_000) throw new HttpException(400, "invalid limit");
                Set("credit_limit_cents", req.CreditLimitCents, "credit_limit");
            }
            if (req.CreditAllowed != null) Set("credit_allowed", req.CreditAllowed.Value ? 1 : 0, "credit_allowed");
            var record = Record(conn, id);
            if (record.CreditAllowed && record.LimitCents <= 0 && (req.CreditAllowed != null || req.CreditLimitCents != null))
                throw new HttpException(400, "pay later needs a limit above zero", "limit_required");

            Audit.Write(conn, info.UserId, created ? "customer_create" : "customer_update", "customer", id, after: new
            {
                changed, consent_history = record.ConsentHistory, credit_allowed = record.CreditAllowed,
                credit_limit_cents = record.LimitCents, active = record.Active
            });
        }

        // ── POST /api/v1/customers/{id}/anonymise ────────────────────────────
        public static object Anonymise(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    Record(conn, id);
                    long balance = CustomerCredit.Balance(conn, id);
                    if (balance != 0)
                        throw new HttpException(409, $"the pay later balance is Rs {Money.Format(balance)}; settle it first", "balance_not_zero");
                    ClearMessages(conn, id);            // while the phone number is still known
                    conn.Exec(@"UPDATE customers SET name_enc=@n, phone_enc=NULL, phone_hash=NULL, dob=NULL, dob_enc=NULL, address_enc=NULL,
                                    consent_history=0, consent_refill=0, consent_promo=0, consent_history_at=NULL, consent_refill_at=NULL,
                                    consent_promo_at=NULL, consent_by=@u, active=0, credit_allowed=0, anonymised_at=datetime('now') WHERE id=@id",
                        ("@n", Crypto.Encrypt(Removed)), ("@u", info.UserId), ("@id", id));
                    Audit.Write(conn, info.UserId, "customer_anonymise", "customer", id);
                });
                return Load(conn, id, info);
            }
        }

        /// <summary>
        /// Takes the number and the text out of the customer's messages, and out of any typed to the same number without
        /// naming a customer (QS-5). The rows stay for the count; one not yet sent is cancelled.
        /// </summary>
        private static void ClearMessages(SQLiteConnection conn, int id)
        {
            string phone = conn.Rows("SELECT phone_enc FROM customers WHERE id=@id", r => Plain(r, 0), ("@id", id)).FirstOrDefault();
            var ids = conn.Rows("SELECT id FROM outbox_messages WHERE customer_id=@id", r => r.Num(0), ("@id", id));
            if (phone != null)
                ids.AddRange(conn.Rows("SELECT id, phone_enc FROM outbox_messages WHERE customer_id IS NULL AND kind<>'closing'",
                        r => new { Id = r.Num(0), Phone = Plain(r, 1) })
                    .Where(m => MessageHandler.Normalise(m.Phone) == MessageHandler.Normalise(phone)).Select(m => m.Id));
            byte[] empty = Crypto.Encrypt("");
            foreach (long message in ids)
                conn.Exec(@"UPDATE outbox_messages SET phone_enc=@e, body_enc=@e, last_error=NULL, next_attempt_at=NULL,
                              status=CASE WHEN status IN ('sent','cancelled') THEN status ELSE 'cancelled' END WHERE id=@id",
                    ("@e", empty), ("@id", message));
        }

        // ── GET /api/v1/customers/{id}/history?offset=&limit= ────────────────
        public static object History(RequestContext rc)
        {
            rc.Auth(MoneyRoles);
            int id = rc.RouteId();
            int limit = Math.Max(1, Math.Min(200, rc.QInt("limit", 50))), offset = Math.Max(0, rc.QInt("offset"));
            using (var conn = Db.Open())
            {
                if (!Record(conn, id).ConsentHistory)
                    throw new HttpException(400, "the customer has not agreed to a purchase history", "no_consent");
                return new CustomerHistoryResponse
                {
                    Total = (int)conn.Long("SELECT COUNT(*) FROM bills WHERE customer_id=@c", ("@c", id)),
                    Bills = conn.Rows(@"SELECT b.id,b.bill_no,b.paid_at,b.status,
                               (SELECT GROUP_CONCAT(i.name || ' x' || l.qty, ', ') FROM bill_lines l JOIN items i ON i.id=l.item_id WHERE l.bill_id=b.id),
                               (SELECT SUM(qty) FROM bill_lines WHERE bill_id=b.id), b.net_cents
                               FROM bills b WHERE b.customer_id=@c ORDER BY b.id DESC LIMIT @n OFFSET @o",
                        r => new CustomerBill { Id = r.Int(0), BillNo = r.Str(1), PaidAt = r.Str(2), Status = r.Str(3), Items = r.Str(4), Qty = r.Int(5), NetCents = r.Num(6) },
                        ("@c", id), ("@n", limit), ("@o", offset))
                };
            }
        }

        // ── GET /api/v1/customers/{id}/statement?from=&to= ───────────────────
        public static object Statement(RequestContext rc)
        {
            var info = rc.Auth(MoneyRoles);
            int id = rc.RouteId();
            string to = rc.Q("to"), from = rc.Q("from");
            if (to == "") to = Db.Today;
            if (from == "") from = to.Length >= 8 ? to.Substring(0, 8) + "01" : to;
            if (!GrnHandler.IsDate(from) || !GrnHandler.IsDate(to) || string.CompareOrdinal(from, to) > 0)
                throw new HttpException(400, "from and to must be yyyy-MM-dd, from first");
            using (var conn = Db.Open())
            {
                var result = new CustomerStatementDto
                {
                    Customer = Load(conn, id, info), From = from, To = to,
                    OpeningCents = conn.Long("SELECT COALESCE(SUM(amount_cents),0) FROM customer_ledger WHERE customer_id=@c AND date(at,'localtime')<@f",
                        ("@c", id), ("@f", from))
                };
                long balance = result.OpeningCents;
                result.Entries = conn.Rows(@"SELECT date(l.at,'localtime'), l.type, l.amount_cents, b.bill_no, l.payment_id, p.method, n.cn_no,
                               (SELECT reason FROM reversals WHERE kind='customer_payment' AND source_id=l.payment_id)
                        FROM customer_ledger l LEFT JOIN bills b ON b.id=l.bill_id LEFT JOIN customer_payments p ON p.id=l.payment_id
                        LEFT JOIN credit_notes n ON n.id=l.credit_note_id
                        WHERE l.customer_id=@c AND date(l.at,'localtime') BETWEEN @f AND @t ORDER BY l.id",
                    r =>
                    {
                        string type = r.Str(1);
                        long amount = r.Num(2);
                        return new AccountEntry
                        {
                            Id = type == "payment" || type == "cancel" && !r.IsDBNull(4) ? r.Int(4) : 0,
                            Date = r.Str(0), Type = type == "cancel" && (!r.IsDBNull(4) || r.IsDBNull(6) && amount > 0) ? "reversal" : type, ChargeCents = amount > 0 ? amount : 0, PaidCents = amount < 0 ? -amount : 0,
                            Number = !r.IsDBNull(4) ? PaymentNo(r.Num(4)) : type == "return" ? r.Str(6) : r.Str(3),
                            Details = type == "bill" ? "Bill" : type == "payment" ? "Payment (" + r.Str(5) + ")" + (r.IsDBNull(7) ? "" : " (reversed)")
                                    : type == "cancel" && !r.IsDBNull(4) ? "Payment reversed: " + r.Str(7)
                                    : type == "cancel" && amount > 0 ? "Cheque not paid"       // a bill cancellation only takes off
                                    : type == "cancel" ? "Bill cancelled" : "Return on " + r.Str(3)
                        };
                    }, ("@c", id), ("@f", from), ("@t", to));
                foreach (var e in result.Entries) e.BalanceCents = balance += e.ChargeCents - e.PaidCents;
                result.ClosingCents = balance;
                return result;
            }
        }

        private static string PaymentNo(long id) => $"CP{id:D6}";

        // ── POST /api/v1/customers/{id}/payments ─────────────────────────────
        /// <summary>
        /// Money taken against the account. Cash is also a paid_in of the caller's shift, so the drawer's expected cash
        /// needs no rule of its own. A repeat of the same request_id records nothing more.
        /// </summary>
        public static object Pay(RequestContext rc)
        {
            var info = rc.Auth("cashier", "owner");
            int id = rc.RouteId();
            var req = rc.Required<CustomerPaymentRequest>();
            if (req.AmountCents <= 0) throw new HttpException(400, "amount must be positive");
            if (!new[] { "cash", "card", "cheque", "transfer" }.Contains(req.Method)) throw new HttpException(400, "method must be cash, card, cheque or transfer");
            if (!Guid.TryParse(req.RequestId, out var guid)) throw new HttpException(400, "request_id (a GUID) required");
            string requestId = guid.ToString("N");
            string chequeNo = Clean(req.ChequeNo), chequeDate = Clean(req.ChequeDate), bank = Clean(req.Bank), reference = Clean(req.Reference), last4 = Clean(req.CardLast4);
            if (req.Method == "cheque")
            {
                if (chequeNo == null) throw new HttpException(400, "cheque number required");
                if (chequeDate != null && !GrnHandler.IsDate(chequeDate)) throw new HttpException(400, "cheque_date must be yyyy-MM-dd");
                chequeDate = chequeDate ?? Db.Today;
            }
            else chequeNo = chequeDate = bank = null;
            if (last4 != null && !Regex.IsMatch(last4, "^[0-9]{4}$")) throw new HttpException(400, "card_last4 must be 4 digits");
            // never let a full card number be stored
            if (req.Method == "card" && reference != null && Regex.IsMatch(reference, @"(\d[ -]?){13}"))
                throw new HttpException(400, "do not enter the card number; use the approval code", "card_number_rejected");

            using (var conn = Db.Open())
            {
                string company = null;
                if (req.Method == "card")
                    company = SettingsHandler.Companies(conn).FirstOrDefault(c => string.Equals(c, req.CardCompany?.Trim(), StringComparison.OrdinalIgnoreCase))
                              ?? throw new HttpException(422, "choose the card company", "card_company_required");
                else last4 = null;

                CustomerPaymentResponse result = null;
                Db.WithImmediate(conn, () =>
                {
                    Record(conn, id);
                    // the request_id is the whole key: a second real cheque of the same amount comes with its own id
                    var earlier = conn.Rows("SELECT id,customer_id,amount_cents,method,cheque_no,bank,reference FROM customer_payments WHERE request_id=@r",
                        r => new { Id = r.Num(0), Customer = r.Num(1), Amount = r.Num(2), Method = r.Str(3), ChequeNo = r.Str(4), Bank = r.Str(5), Reference = r.Str(6) },
                        ("@r", requestId)).FirstOrDefault();
                    if (earlier != null)
                    {
                        if (earlier.Customer != id || earlier.Amount != req.AmountCents || earlier.Method != req.Method ||
                            earlier.ChequeNo != chequeNo || earlier.Bank != bank || earlier.Reference != reference)
                            throw new HttpException(409, "request_id was already used for another payment", "request_reused");
                        result = new CustomerPaymentResponse { Id = (int)earlier.Id, Number = PaymentNo(earlier.Id), AmountCents = earlier.Amount, BalanceCents = CustomerCredit.Balance(conn, id) };
                        return;
                    }
                    long balance = CustomerCredit.Balance(conn, id);
                    if (req.AmountCents > balance)
                        throw new HttpException(409, $"the customer owes only Rs {Money.Format(Math.Max(0, balance))}", "over_payment");
                    var shift = conn.Scalar("SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL", ("@u", info.UserId));
                    if (shift == null && req.Method == "cash")
                        throw new HttpException(409, "open a shift before taking cash", "shift_required");

                    long paymentId = conn.Insert(@"INSERT INTO customer_payments(customer_id,amount_cents,method,cheque_no,cheque_date,bank,reference,
                                                       card_last4,card_company,shift_id,received_by,request_id)
                                                   VALUES(@c,@a,@m,@cn,@cd,@bk,@rf,@l4,@co,@s,@u,@r)",
                        ("@c", id), ("@a", req.AmountCents), ("@m", req.Method), ("@cn", chequeNo), ("@cd", chequeDate), ("@bk", bank),
                        ("@rf", reference), ("@l4", last4), ("@co", company), ("@s", shift), ("@u", info.UserId), ("@r", requestId));
                    CustomerCredit.Add(conn, info.UserId, id, "payment", -req.AmountCents, paymentId: paymentId);
                    if (req.Method == "cash")
                        conn.Exec("INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id) VALUES(@s,'paid_in',@a,@r,@u)",
                            ("@s", shift), ("@a", req.AmountCents), ("@r", "Pay later settlement " + PaymentNo(paymentId)), ("@u", info.UserId));
                    Audit.Write(conn, info.UserId, "customer_payment", "customer", id,
                        after: new { number = PaymentNo(paymentId), req.AmountCents, req.Method, balance_cents = balance - req.AmountCents });
                    result = new CustomerPaymentResponse { Id = (int)paymentId, Number = PaymentNo(paymentId), AmountCents = req.AmountCents, BalanceCents = balance - req.AmountCents };
                });
                return result;
            }
        }

        private static string Clean(string s)
        {
            s = s?.Trim();
            if (string.IsNullOrEmpty(s)) return null;
            if (s.Length > 60) throw new HttpException(400, "a text is too long (60 characters)");
            return s;
        }

        // ── POST /api/v1/customers/{id}/loyalty/redeem-preview ───────────────
        public static object RedeemPreview(RequestContext rc)
        {
            rc.Auth("cashier", "owner");
            int id = rc.RouteId();
            var req = rc.Required<RedeemPreviewRequest>();
            if (req.GrossCents < 0 || req.Points < 0) throw new HttpException(400, "gross_cents and points cannot be negative");
            using (var conn = Db.Open())
            {
                Record(conn, id);
                long value = Loyalty.PointValue(conn), held = Loyalty.Balance(conn, id);
                long max = value > 0 ? Math.Max(0, Math.Min(held, req.GrossCents / value)) : 0;
                long points = Math.Min(req.Points, max);
                return new RedeemPreview { Enabled = value > 0, BalancePoints = held, PointValueCents = value, MaxPoints = max, Points = points, DiscountCents = points * value };
            }
        }
    }
}
