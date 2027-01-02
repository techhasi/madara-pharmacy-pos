using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;
using Newtonsoft.Json;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// What the shop owes its suppliers: confirmed goods received invoices, less return credits, less payments.
    /// For "overdue", payments and credits not set against an invoice are taken off the oldest due first (OQ-62).
    /// </summary>
    public static class SupplierHandler
    {
        private const long MaxCents = 1_000_000_000_000;
        private static readonly string[] Methods = { "cash", "cheque", "transfer" };
        private static readonly string[] Reasons = { "expired", "damaged", "recalled", "wrong_item", "other" };

        internal static void CheckCreditDays(int? days)
        {
            if (days < 0 || days > 365) throw new HttpException(400, "credit_days must be 0 to 365");
        }

        /// <summary>A supplier's credit limit is the owner's to set; 0 means none.</summary>
        internal static void CheckCreditLimit(TokenInfo user, long? cents)
        {
            if (cents == null) return;
            if (!user.HasRole("owner")) throw new HttpException(403, "only the owner sets a credit limit");
            if (cents < 0 || cents > MaxCents) throw new HttpException(400, "invalid credit limit");
        }

        // a GRN without a recorded value (made before invoice values) is worth what its lines add up to
        private const string Invoices = @"
            SELECT g.id, g.supplier_id, g.invoice_no, g.invoice_date, g.due_date,
                   COALESCE(g.invoice_total_cents,
                            (SELECT SUM(l.received_qty * l.unit_cost_cents) FROM grn_lines l WHERE l.grn_id=g.id), 0),
                   COALESCE((SELECT SUM(a.amount_cents) FROM supplier_payment_allocations a WHERE a.grn_id=g.id AND a.payment_id NOT IN (SELECT source_id FROM reversals WHERE kind='supplier_payment')), 0),
                   g.vat_cents, g.cash_bill, g.pay_at_cashier, g.received_at
            FROM grns g WHERE g.status='confirmed' AND (@s IS NULL OR g.supplier_id=@s)";

        private sealed class Invoice : SupplierInvoice
        {
            // used in here only: they are not part of the statement answer
            [Newtonsoft.Json.JsonIgnore] public int SupplierId;
            [Newtonsoft.Json.JsonIgnore] public long VatCents;
            [Newtonsoft.Json.JsonIgnore] public bool CashBill;
            [Newtonsoft.Json.JsonIgnore] public bool PayAtCashier;
            [Newtonsoft.Json.JsonIgnore] public string ReceivedAt;
        }

        private static List<Invoice> LoadInvoices(SQLiteConnection conn, int? supplier) => LoadInvoices(conn, Invoices, supplier);

        private static List<Invoice> LoadInvoices(SQLiteConnection conn, string sql, int? supplier)
            => conn.Rows(sql, r => new Invoice
            {
                GrnId = r.Int(0), SupplierId = r.Int(1), InvoiceNo = r.Str(2), InvoiceDate = r.Str(3), DueDate = r.Str(4),
                TotalCents = r.Num(5), PaidCents = r.Num(6), OpenCents = r.Num(5) - r.Num(6),
                VatCents = r.Num(7), CashBill = r.Int(8) == 1, PayAtCashier = r.Int(9) == 1, ReceivedAt = r.Str(10)
            }, ("@s", supplier));

        private static Dictionary<int, long> Sums(SQLiteConnection conn, string sql, int? supplier)
            => conn.Rows(sql, r => new { Id = r.Int(0), Sum = r.Num(1) }, ("@s", supplier)).ToDictionary(x => x.Id, x => x.Sum);

        /// <summary>Accounts with balances, of one supplier or of all. Also returns the unallocated credit of each.</summary>
        private static List<(SupplierAccount Account, long Unallocated)> Load(SQLiteConnection conn, int? supplier, List<Invoice> invoices)
        {
            var returned = Sums(conn, @"SELECT supplier_id, SUM(total_cents) FROM supplier_returns
                                        WHERE status='confirmed' AND (@s IS NULL OR supplier_id=@s) GROUP BY supplier_id", supplier);
            var paid = Sums(conn, @"SELECT supplier_id, SUM(amount_cents) FROM supplier_payments
                                    WHERE (@s IS NULL OR supplier_id=@s) AND id NOT IN (SELECT source_id FROM reversals WHERE kind='supplier_payment')
                                    GROUP BY supplier_id", supplier);
            var bySupplier = invoices.ToLookup(i => i.SupplierId);
            string today = Db.Today, week = DateTime.Today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            return conn.Rows(@"SELECT id,name,phone,address,credit_days,cheque_payee,credit_limit_cents FROM suppliers WHERE (@s IS NULL AND active=1) OR id=@s ORDER BY name COLLATE NOCASE",
                r => new SupplierAccount { Id = r.Int(0), Name = r.Str(1), Phone = r.Str(2), Address = r.Str(3), CreditDays = r.Int(4), ChequePayee = r.Str(5), CreditLimitCents = r.Num(6) },
                ("@s", supplier)).Select(account =>
            {
                var own = bySupplier[account.Id].ToList();
                returned.TryGetValue(account.Id, out long back);
                paid.TryGetValue(account.Id, out long money);
                account.OutstandingCents = own.Sum(i => i.TotalCents) - back - money;
                long unallocated = back + money - own.Sum(i => i.PaidCents), credit = unallocated;
                foreach (var i in own.OrderBy(i => i.DueDate == null).ThenBy(i => i.DueDate, StringComparer.Ordinal)
                                     .ThenBy(i => i.InvoiceDate, StringComparer.Ordinal).ThenBy(i => i.GrnId))
                {
                    long used = Math.Max(0, Math.Min(credit, i.OpenCents));
                    credit -= used;
                    long open = i.OpenCents - used;
                    if (i.DueDate == null || open <= 0) continue;
                    if (string.CompareOrdinal(i.DueDate, today) < 0) account.OverdueCents += open;
                    else if (string.CompareOrdinal(i.DueDate, week) <= 0) account.DueWeekCents += open;
                }
                return (account, unallocated);
            }).ToList();
        }

        private static void RequireSupplier(SQLiteConnection conn, int id, int status = 404)
        {
            // 422 is a new payment or return: a removed supplier takes neither
            if (conn.Scalar("SELECT id FROM suppliers WHERE id=@s AND (@any OR active=1)", ("@s", id), ("@any", status != 422)) == null)
                throw new HttpException(status, "supplier not found");
        }

        // ── GET /api/v1/supplier-accounts ────────────────────────────────────
        public static object Accounts(RequestContext rc)
        {
            rc.Auth("preparer", "owner");
            using (var conn = Db.Open())
                return new SupplierAccountsDto { Suppliers = Load(conn, null, LoadInvoices(conn, null)).Select(x => x.Account).ToList() };
        }

        // ── GET /api/v1/suppliers/{id}/credit ────────────────────────────────
        /// <summary>For the goods received screen: what is owed, the limit and the last GRN of this supplier.</summary>
        public static object Credit(RequestContext rc)
        {
            var info = rc.Auth();
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                StockAccess.DemandPurchasing(conn, info);
                using (conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
                {
                    RequireSupplier(conn, id);
                    var account = Load(conn, id, LoadInvoices(conn, id)).Single().Account;
                    var last = conn.Scalar("SELECT MAX(id) FROM grns WHERE supplier_id=@s AND status='confirmed'", ("@s", id));
                    return new SupplierCreditDto
                    {
                        OutstandingCents = account.OutstandingCents, CreditLimitCents = account.CreditLimitCents,
                        LastGrnNo = last == null ? (int?)null : Convert.ToInt32(last)
                    };
                }
            }
        }

        // ── PATCH /api/v1/suppliers/{id} ─────────────────────────────────────
        public static object Update(RequestContext rc)
        {
            var info = rc.Auth("preparer", "owner");
            int id = rc.RouteId();
            var req = rc.Required<CreateSupplierRequest>();
            string name = req.Name?.Trim();
            if (name == "") throw new HttpException(400, "name required");
            CheckCreditDays(req.CreditDays);
            CheckCreditLimit(info, req.CreditLimitCents);
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var before = conn.Rows("SELECT name,phone,address,credit_days,cheque_payee,credit_limit_cents FROM suppliers WHERE id=@s",
                        r => new { name = r.Str(0), phone = r.Str(1), address = r.Str(2), credit_days = r.Int(3), cheque_payee = r.Str(4), credit_limit_cents = r.Num(5) }, ("@s", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "supplier not found");
                    if (name != null && conn.Scalar("SELECT id FROM suppliers WHERE name=@n COLLATE NOCASE AND id<>@s", ("@n", name), ("@s", id)) != null)
                        throw new HttpException(409, "supplier already exists");
                    conn.Exec(@"UPDATE suppliers SET name=COALESCE(@n,name), phone=COALESCE(@p,phone), address=COALESCE(@a,address),
                                credit_days=COALESCE(@c,credit_days), cheque_payee=COALESCE(@y,cheque_payee),
                                credit_limit_cents=COALESCE(@l,credit_limit_cents) WHERE id=@s",
                        ("@n", name), ("@p", req.Phone), ("@a", req.Address), ("@c", req.CreditDays), ("@y", req.ChequePayee?.Trim()),
                        ("@l", req.CreditLimitCents), ("@s", id));
                    Audit.Write(conn, info.UserId, "supplier_update", "supplier", id, before: before,
                        after: new { name, phone = req.Phone, address = req.Address, credit_days = req.CreditDays, cheque_payee = req.ChequePayee, credit_limit_cents = req.CreditLimitCents });
                });
                return new { id };
            }
        }

        // ── POST /api/v1/suppliers/{id}/deactivate ───────────────────────────
        /// <summary>Takes a supplier off the lists. Refused while money or an order is open; history keeps the name.</summary>
        public static object Deactivate(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var account = Load(conn, id, LoadInvoices(conn, id)).Select(x => x.Account).FirstOrDefault()
                        ?? throw new HttpException(404, "supplier not found");
                    if (account.OutstandingCents != 0)
                        throw new HttpException(409, "this supplier's account is not settled; it cannot be removed", "balance_open");
                    if (conn.Long("SELECT COUNT(*) FROM purchase_orders WHERE supplier_id=@s AND status IN ('draft','sent','part_received')", ("@s", id)) > 0)
                        throw new HttpException(409, "this supplier has an open purchase order; cancel or close it first", "order_open");
                    if (conn.Long("SELECT COUNT(*) FROM grns WHERE supplier_id=@s AND status='pending'", ("@s", id)) > 0)
                        throw new HttpException(409, "this supplier has goods received waiting to be confirmed", "grn_pending");
                    if (conn.Exec("UPDATE suppliers SET active=0 WHERE id=@s AND active=1", ("@s", id)) == 0)
                        throw new HttpException(409, "this supplier was already removed");
                    Audit.Write(conn, info.UserId, "supplier_deactivate", "supplier", id, after: new { name = account.Name });
                });
                return new { id };
            }
        }

        // ── GET /api/v1/suppliers/{id}/statement ─────────────────────────────
        public static object Statement(RequestContext rc)
        {
            var info = rc.Auth("preparer", "owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            // one read transaction, so the lines and the balance are of the same moment
            using (conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
            {
                RequireSupplier(conn, id);
                bool cost = StockAccess.Allowed(conn, info.UserId, info.Role);
                var invoices = LoadInvoices(conn, id);
                var account = Load(conn, id, invoices).Single();

                // (entry, time) so that entries of one day keep the order they were made in
                var entries = new List<(StatementEntry Entry, string At)>();
                var at = conn.Rows("SELECT id, received_at FROM grns WHERE supplier_id=@s", r => new { Id = r.Int(0), At = r.Str(1) }, ("@s", id))
                    .ToDictionary(x => x.Id, x => x.At);
                entries.AddRange(invoices.Select(i => (new StatementEntry
                {
                    Date = i.InvoiceDate, Type = "grn", Id = i.GrnId, Number = i.InvoiceNo, ChargeCents = i.TotalCents,
                    VatCents = i.VatCents,
                    Details = "Goods received" + (i.CashBill ? " (cash bill)" : "") +
                              (i.VatCents == 0 ? "" : ", includes VAT Rs " + Money.Format(i.VatCents)) +
                              (i.DueDate == null ? "" : ", due " + i.DueDate)
                }, at[i.GrnId])));
                entries.AddRange(conn.Rows(@"SELECT id, date(issued_at,'localtime'), sr_no, reason, total_cents, issued_at
                                             FROM supplier_returns WHERE supplier_id=@s AND status='confirmed'",
                    r => (new StatementEntry
                    {
                        Id = r.Int(0), Date = r.Str(1), Type = "return", Number = r.Str(2),
                        Details = "Returned: " + r.Str(3).Replace('_', ' '), CreditCents = r.Num(4)
                    }, r.Str(5)), ("@s", id)));
                entries.AddRange(conn.Rows(@"SELECT id, date(paid_at,'localtime'), method, cheque_no, cheque_date, reference, note, amount_cents, paid_at, payee
                                             FROM supplier_payments WHERE supplier_id=@s",
                    r => (new StatementEntry
                    {
                        Id = r.Int(0), Date = r.Str(1), Type = "payment", Number = $"SP{r.Int(0):D6}", CreditCents = r.Num(7),
                        Details = string.Join(", ", new[]
                        {
                            r.Str(2) == "cheque" ? $"Cheque {r.Str(3)} dated {r.Str(4)}" + (string.IsNullOrEmpty(r.Str(9)) ? "" : " to " + r.Str(9)) : r.Str(2) == "cash" ? "Cash" : "Transfer",
                            r.Str(5), r.Str(6)
                        }.Where(x => !string.IsNullOrEmpty(x)))
                    }, r.Str(8)), ("@s", id)));

                // a reversed payment stays on the statement, with the line that takes it back out
                var reversed = conn.Rows(@"SELECT p.id, date(v.reversed_at,'localtime'), p.amount_cents, v.reason, v.reversed_at
                                           FROM reversals v JOIN supplier_payments p ON p.id=v.source_id WHERE v.kind='supplier_payment' AND p.supplier_id=@s",
                    r => (new StatementEntry
                    {
                        Id = r.Int(0), Date = r.Str(1), Type = "reversal", Number = $"SP{r.Int(0):D6}", ChargeCents = r.Num(2),
                        Details = "Payment reversed: " + r.Str(3)
                    }, r.Str(4)), ("@s", id));
                foreach (var entry in entries.Where(e => e.Entry.Type == "payment" && reversed.Any(v => v.Item1.Id == e.Entry.Id)))
                    entry.Entry.Details += " (reversed)";
                entries.AddRange(reversed);

                long balance = 0;
                // returns are credited at cost. Staff who may not see cost get no return value, no balance from the first
                // return on (it would give the value away) and no unallocated figure, which includes returns (OQ-181)
                var result = new SupplierStatementDto { Supplier = account.Account, UnallocatedCents = cost ? account.Unallocated : (long?)null };
                bool hidden = false;
                foreach (var (entry, _) in entries.OrderBy(e => e.Entry.Date, StringComparer.Ordinal).ThenBy(e => e.At, StringComparer.Ordinal))
                {
                    balance += entry.ChargeCents - (entry.CreditCents ?? 0);
                    if (!cost && entry.Type == "return") { entry.CreditCents = null; hidden = true; }
                    entry.BalanceCents = hidden ? (long?)null : balance;
                    result.Entries.Add(entry);
                }
                result.Invoices = invoices.Where(i => i.OpenCents > 0)
                    .OrderBy(i => i.DueDate == null).ThenBy(i => i.DueDate, StringComparer.Ordinal).ThenBy(i => i.InvoiceDate, StringComparer.Ordinal)
                    .Cast<SupplierInvoice>().ToList();
                return result;
            }
        }

        // ── POST /api/v1/supplier-payments ───────────────────────────────────
        public static object Pay(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<SupplierPaymentRequest>();
            if (req.AmountCents <= 0 || req.AmountCents > MaxCents) throw new HttpException(400, "amount must be more than zero");
            if (!Methods.Contains(req.Method)) throw new HttpException(400, "method must be cash, cheque or transfer");
            bool cheque = req.Method == "cheque";
            if (cheque && (string.IsNullOrWhiteSpace(req.ChequeNo) || !GrnHandler.IsDate(req.ChequeDate)))
                throw new HttpException(400, "a cheque needs cheque_no and cheque_date (yyyy-MM-dd)");
            var allocations = req.Allocations ?? new List<PaymentAllocation>();
            if (allocations.Any(a => a == null)) throw new HttpException(400, "an allocation is empty");
            if (allocations.Any(a => a.AmountCents <= 0 || a.AmountCents > req.AmountCents) ||
                allocations.Select(a => a.GrnId).Distinct().Count() != allocations.Count ||
                allocations.Sum(a => a.AmountCents) > req.AmountCents)
                throw new HttpException(400, "allocations must be positive, one per invoice, and no more than the payment in total");
            string requestId = Audit.RequestId(req.RequestId);
            // what was asked for: a repeat of the id must ask for the same
            string sent = JsonConvert.SerializeObject(new object[]
            {
                req.SupplierId, req.AmountCents, req.Method, cheque ? req.ChequeNo.Trim() : null, cheque ? req.ChequeDate : null,
                cheque ? req.Payee?.Trim() ?? "" : null, req.Reference?.Trim() ?? "", req.Note?.Trim() ?? "",
                allocations.OrderBy(a => a.GrnId).Select(a => new[] { a.GrnId, a.AmountCents })
            });

            using (var conn = Db.Open())
            {
                long id = 0, outstanding = 0;
                string savedAt = null;          // set when this is a repeat of a payment already recorded
                Db.WithImmediate(conn, () =>
                {
                    // checked first: a retry must succeed even when the invoices it paid are now closed
                    var earlier = Audit.Earlier(conn, "supplier_payment", "supplier_payment", requestId);
                    if (earlier != null)
                    {
                        if (earlier.Value.UserId != info.UserId || (string)earlier.Value.After["sent"] != sent)
                            throw new HttpException(409, "request_id was already used for another payment", "request_reused");
                        id = earlier.Value.EntityId;
                        savedAt = earlier.Value.At;
                        outstanding = Load(conn, req.SupplierId, LoadInvoices(conn, req.SupplierId)).Single().Account.OutstandingCents;
                        return;
                    }
                    RequireSupplier(conn, req.SupplierId, 422);
                    var invoices = LoadInvoices(conn, req.SupplierId);
                    foreach (var a in allocations)
                    {
                        var invoice = invoices.FirstOrDefault(i => i.GrnId == a.GrnId)
                            ?? throw new HttpException(422, "invoice is not a confirmed one of this supplier");
                        if (a.AmountCents > invoice.OpenCents)
                            throw new HttpException(422, "more than is open on invoice " + invoice.InvoiceNo, "over_allocation");
                    }
                    string payee = Payee(conn, req.SupplierId, req.Method, req.Payee);
                    id = Record(conn, info.UserId, req, allocations, payee, requestId, sent);
                    outstanding = Load(conn, req.SupplierId, LoadInvoices(conn, req.SupplierId)).Single().Account.OutstandingCents;
                });
                return new { id, outstanding_cents = outstanding, already_saved_at = savedAt };
            }
        }

        private static string Payee(SQLiteConnection conn, int supplier, string method, string given)
            => method != "cheque" ? null : !string.IsNullOrWhiteSpace(given) ? given.Trim()
                : conn.Text("SELECT cheque_payee FROM suppliers WHERE id=@s", ("@s", supplier));

        /// <summary>Writes a checked payment and what it is set against; the caller holds the write transaction.</summary>
        private static long Record(SQLiteConnection conn, int user, SupplierPaymentRequest req, List<PaymentAllocation> allocations, string payee,
            string requestId = null, string sent = null, long? shiftId = null)
        {
            bool cheque = req.Method == "cheque";
            long id = conn.Insert(@"INSERT INTO supplier_payments(supplier_id,amount_cents,method,cheque_no,cheque_date,reference,note,paid_by,payee,shift_id)
                                    VALUES(@s,@a,@m,@cn,@cd,@r,@n,@u,@y,@sh)",
                ("@s", req.SupplierId), ("@a", req.AmountCents), ("@m", req.Method),
                ("@cn", cheque ? req.ChequeNo.Trim() : null), ("@cd", cheque ? req.ChequeDate : null),
                ("@r", req.Reference?.Trim()), ("@n", req.Note?.Trim()), ("@u", user), ("@y", payee), ("@sh", shiftId));
            foreach (var a in allocations)
                conn.Exec("INSERT INTO supplier_payment_allocations(payment_id,grn_id,amount_cents) VALUES(@p,@g,@a)",
                    ("@p", id), ("@g", a.GrnId), ("@a", a.AmountCents));
            Audit.Write(conn, user, "supplier_payment", "supplier_payment", id,
                after: new { supplier_id = req.SupplierId, amount_cents = req.AmountCents, method = req.Method, cheque_no = req.ChequeNo, payee, allocations, sent }, requestId: requestId);
            return id;
        }

        /// <summary>
        /// "Paid now" on goods received: the net of that GRN, set against it, inside the confirming transaction.
        /// Whoever may confirm the GRN may record this (open question OQ-81). Null when there is nothing to pay.
        /// </summary>
        internal static long? PayOnReceipt(SQLiteConnection conn, int user, int supplier, int grn, long net, PaidNow paid)
        {
            if (net <= 0) return null;
            var req = new SupplierPaymentRequest
            {
                SupplierId = supplier, AmountCents = net, Method = paid.Method, ChequeNo = paid.ChequeNo, ChequeDate = paid.ChequeDate,
                Note = "Paid on receipt, GRN " + grn
            };
            return Record(conn, user, req, new List<PaymentAllocation> { new PaymentAllocation { GrnId = grn, AmountCents = net } },
                Payee(conn, supplier, paid.Method, paid.Payee));
        }

        // ── GET /api/v1/cashier/supplier-bills ───────────────────────────────
        /// <summary>The bills marked "Pay at cashier" that are still owed. No cost of any item is in it.</summary>
        public static object CashierBills(RequestContext rc)
        {
            rc.Auth("cashier", "owner");
            using (var conn = Db.Open())
            using (conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
                return new CashierBillList { Bills = WaitingAtCashier(conn, null) };
        }

        // suppliers with a marked bill not yet paid against it; found first, so the rest of the history is not read
        private const string WithMarkedBills = @"
            SELECT DISTINCT g.supplier_id, s.name FROM grns g JOIN suppliers s ON s.id=g.supplier_id AND s.active=1
            WHERE g.pay_at_cashier=1 AND g.status='confirmed' AND (@s IS NULL OR g.supplier_id=@s)
              AND COALESCE(g.invoice_total_cents,
                           (SELECT SUM(l.received_qty * l.unit_cost_cents) FROM grn_lines l WHERE l.grn_id=g.id), 0) >
                  COALESCE((SELECT SUM(a.amount_cents) FROM supplier_payment_allocations a WHERE a.grn_id=g.id
                            AND a.payment_id NOT IN (SELECT source_id FROM reversals WHERE kind='supplier_payment')), 0)";

        private static List<CashierBill> WaitingAtCashier(SQLiteConnection conn, int? supplier)
        {
            var bills = new List<CashierBill>();
            foreach (var (id, name) in conn.Rows(WithMarkedBills, r => (r.Int(0), r.Str(1)), ("@s", supplier)))
            {
                var invoices = LoadInvoices(conn, Invoices.Replace("(@s IS NULL OR g.supplier_id=@s)", "g.supplier_id=@s"), id);
                TakeCredits(conn, id, invoices);
                bills.AddRange(invoices.Where(i => i.PayAtCashier && i.OpenCents > 0).Select(i => new CashierBill
                {
                    GrnId = i.GrnId, Supplier = name, InvoiceNo = i.InvoiceNo, InvoiceDate = i.InvoiceDate, DueCents = i.OpenCents
                }));
            }
            return bills.OrderBy(b => b.InvoiceDate, StringComparer.Ordinal).ThenBy(b => b.GrnId).ToList();
        }

        /// <summary>
        /// Takes returns, and payments not set against an invoice, off what is open, so that cash is never paid for money
        /// or goods the supplier already has (OQ-441). A return comes off the bill its goods came on first. Then each comes
        /// off the bills received by that time, those marked for the cashier first; what is left over goes to later bills.
        /// </summary>
        private static void TakeCredits(SQLiteConnection conn, int supplier, List<Invoice> invoices)
        {
            var came = conn.Rows(@"SELECT DISTINCT l.id, g.id FROM supplier_returns r
                                   JOIN supplier_return_lines l ON l.supplier_return_id=r.id
                                   JOIN batches b ON b.id=l.batch_id
                                   JOIN grn_lines gl ON gl.item_id=b.item_id AND gl.batch_no=b.batch_no AND gl.expiry_date=b.expiry_date
                                   JOIN grns g ON g.id=gl.grn_id AND g.supplier_id=r.supplier_id AND g.status='confirmed'
                                   WHERE r.supplier_id=@s AND r.status='confirmed'",
                r => (Line: r.Num(0), Grn: r.Int(1)), ("@s", supplier)).ToLookup(x => x.Line, x => x.Grn);
            // (line of a return, or 0 for a payment; when; how much)
            var credits = conn.Rows(@"
                SELECT l.id, julianday(r.issued_at), l.unit_cost_cents * (l.qty - l.free_qty)
                FROM supplier_returns r JOIN supplier_return_lines l ON l.supplier_return_id=r.id
                WHERE r.supplier_id=@s AND r.status='confirmed'
                UNION ALL
                SELECT 0, julianday(p.paid_at), p.amount_cents -
                       COALESCE((SELECT SUM(a.amount_cents) FROM supplier_payment_allocations a WHERE a.payment_id=p.id), 0)
                FROM supplier_payments p
                WHERE p.supplier_id=@s AND p.id NOT IN (SELECT source_id FROM reversals WHERE kind='supplier_payment')
                ORDER BY 2",
                r => (Line: r.Num(0), At: r.GetDouble(1), Cents: r.Num(2)), ("@s", supplier));
            var received = conn.Rows("SELECT id, julianday(received_at) FROM grns WHERE supplier_id=@s",
                r => (Id: r.Int(0), At: r.GetDouble(1)), ("@s", supplier)).ToDictionary(x => x.Id, x => x.At);

            // returns first: what came on a known bill is no other bill's credit
            foreach (var credit in credits.OrderBy(c => c.Line == 0))
            {
                long left = credit.Cents;
                // most payments name their invoices in full: nothing is left to place, so no sort (this runs inside BEGIN IMMEDIATE)
                if (left <= 0) continue;
                var order = invoices
                    .OrderBy(i => !came[credit.Line].Contains(i.GrnId))
                    .ThenBy(i => received[i.GrnId] > credit.At)
                    .ThenBy(i => received[i.GrnId] <= credit.At && !i.PayAtCashier)
                    .ThenBy(i => received[i.GrnId]).ThenBy(i => i.GrnId);
                foreach (var i in order)
                {
                    if (left <= 0) break;
                    long used = Math.Max(0, Math.Min(left, i.OpenCents));
                    i.OpenCents -= used;
                    left -= used;
                }
            }
        }

        // ── POST /api/v1/cashier/supplier-bills/{grnId}/pay ──────────────────
        /// <summary>Cash out of the caller's own drawer for one marked bill: a supplier payment that names the shift.</summary>
        public static object PayAtCashier(RequestContext rc)
        {
            var info = rc.Auth("cashier", "owner");
            int grn = rc.RouteId();
            var req = rc.Required<CashierBillPayRequest>();
            if (req.AmountCents <= 0 || req.AmountCents > MaxCents) throw new HttpException(400, "amount must be more than zero");
            string requestId = Audit.RequestId(req.RequestId);
            string sent = JsonConvert.SerializeObject(new object[] { "cashier_bill", grn, req.AmountCents });

            using (var conn = Db.Open())
            {
                long id = 0, left = 0;
                string savedAt = null;          // set when this is a repeat of a payment already recorded
                Db.WithImmediate(conn, () =>
                {
                    var supplier = conn.Scalar("SELECT supplier_id FROM grns WHERE id=@g AND status='confirmed' AND pay_at_cashier=1", ("@g", grn));
                    CashierBill Bill() => WaitingAtCashier(conn, Convert.ToInt32(supplier)).FirstOrDefault(b => b.GrnId == grn);
                    // checked first: a retry must succeed even though the bill is now paid or the shift closed
                    var earlier = Audit.Earlier(conn, "supplier_payment", "supplier_payment", requestId);
                    if (earlier != null)
                    {
                        if (earlier.Value.UserId != info.UserId || (string)earlier.Value.After["sent"] != sent)
                            throw new HttpException(409, "request_id was already used for another payment", "request_reused");
                        id = earlier.Value.EntityId;
                        savedAt = earlier.Value.At;
                        left = Bill()?.DueCents ?? 0;
                        return;
                    }
                    if (supplier == null)
                        throw new HttpException(403, "this bill is not marked to be paid at the cashier", "not_for_cashier");
                    var shift = conn.Scalar("SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL", ("@u", info.UserId))
                        ?? throw new HttpException(409, "Open a shift first. Supplier bills are paid from the cash in your drawer.", "no_shift");
                    var bill = Bill() ?? throw new HttpException(409, "nothing is due on this bill; it is paid, or a payment or return already covers it", "already_paid");
                    // a list looked at before someone else paid part of it
                    if (req.DueCents != bill.DueCents)
                        throw new HttpException(409, $"the amount due on this bill is now Rs {Money.Format(bill.DueCents)}; look at the list again", "due_changed");
                    if (req.AmountCents > bill.DueCents)
                        throw new HttpException(422, $"only Rs {Money.Format(bill.DueCents)} is due on this bill", "over_allocation");
                    var payment = new SupplierPaymentRequest
                    {
                        SupplierId = Convert.ToInt32(supplier), AmountCents = req.AmountCents, Method = "cash", Note = "Paid at cashier, GRN " + grn
                    };
                    id = Record(conn, info.UserId, payment, new List<PaymentAllocation> { new PaymentAllocation { GrnId = grn, AmountCents = req.AmountCents } },
                        null, requestId, sent, Convert.ToInt64(shift));
                    left = Bill()?.DueCents ?? 0;
                });
                return new { id, due_cents = left, already_saved_at = savedAt };
            }
        }

        /// <summary>
        /// The confirmed goods received lines of supplier @s for batch b. A batch number received from two suppliers
        /// is one batch that names only the first, so the others are found here.
        /// </summary>
        private const string Delivered = @" FROM grn_lines l JOIN grns g ON g.id=l.grn_id
            WHERE g.supplier_id=@s AND g.status='confirmed' AND l.item_id=b.item_id AND l.batch_no=b.batch_no
              AND l.expiry_date=b.expiry_date";

        // ── GET /api/v1/suppliers/{id}/batches ───────────────────────────────
        /// <summary>Stock that came from this supplier, sellable and damaged, expired batches included.</summary>
        public static object Batches(RequestContext rc)
        {
            var info = rc.Auth("preparer", "owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                RequireSupplier(conn, id);
                bool cost = StockAccess.Allowed(conn, info.UserId, info.Role);
                return new ReturnableDto
                {
                    Batches = conn.Rows(@"
                        SELECT b.id, i.name, b.batch_no, b.expiry_date, b.remaining_qty,
                               CASE WHEN b.supplier_id=@s THEN b.cost_cents ELSE
                                 (SELECT l.unit_cost_cents" + Delivered + @" ORDER BY l.id DESC LIMIT 1) END,
                               COALESCE((SELECT SUM(sr.qty) FROM stock_reservations sr WHERE sr.batch_id=b.id AND sr.released_at IS NULL),0),
                               b.damaged_qty, b.free_qty, b.damaged_free_qty
                        FROM batches b JOIN items i ON i.id=b.item_id
                        WHERE (b.supplier_id=@s OR EXISTS(SELECT 1" + Delivered + @"))
                          AND (b.remaining_qty>0 OR b.damaged_qty>0) ORDER BY b.expiry_date, i.name",
                        r => new ReturnableBatch
                        {
                            BatchId = r.Int(0), Name = r.Str(1), BatchNo = r.Str(2), ExpiryDate = r.Str(3), Remaining = r.Int(4),
                            CostCents = cost ? r.Num(5) : (long?)null, Reserved = r.Int(6), Damaged = r.Int(7), Free = r.Int(8), DamagedFree = r.Int(9)
                        }, ("@s", id))
                };
            }
        }

        // ── POST /api/v1/supplier-returns ────────────────────────────────────
        public static object Return(RequestContext rc)
        {
            var info = rc.Auth("preparer", "owner");
            var req = rc.Required<SupplierReturnRequest>();
            if (!Reasons.Contains(req.Reason)) throw new HttpException(400, "reason must be " + string.Join(", ", Reasons));
            if (req.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");
            if (req.Lines.Any(l => l == null)) throw new HttpException(400, "a line is empty");
            if (req.Lines.Any(l => l.Qty <= 0 || l.Qty > 1_000_000) ||
                req.Lines.Select(l => (l.BatchId, l.FromDamaged)).Distinct().Count() != req.Lines.Count)
                throw new HttpException(400, "each batch once, with a quantity of 1 or more");

            using (var conn = Db.Open())
            {
                SupplierReturnDto result = null;
                Db.WithImmediate(conn, () =>
                {
                    RequireSupplier(conn, req.SupplierId, 422);
                    long id = conn.Insert(@"INSERT INTO supplier_returns(sr_no,supplier_id,reason,note,total_cents,issued_by,status)
                                            VALUES('tmp-'||hex(randomblob(8)),@s,@r,@n,0,@u,'confirmed')",
                        ("@s", req.SupplierId), ("@r", req.Reason), ("@n", req.Note?.Trim()), ("@u", info.UserId));
                    long total = 0;
                    foreach (var l in req.Lines)
                    {
                        var batch = conn.Rows(@"SELECT item_id, supplier_id, cost_cents, remaining_qty - free_qty, damaged_qty - damaged_free_qty
                                                FROM batches WHERE id=@b",
                            r => new { Item = r.Int(0), Supplier = r.Int(1), Cost = r.Num(2), Paid = r.Num(3), PaidDamaged = r.Num(4) }, ("@b", l.BatchId)).FirstOrDefault()
                            ?? throw new HttpException(422, "batch not found");
                        long cost = batch.Cost;
                        if (batch.Supplier != req.SupplierId)
                        {
                            // a later supplier of a shared batch: no more than it delivered, at what it charged
                            var from = new (string, object)[] { ("@s", req.SupplierId), ("@b", l.BatchId) };
                            var last = conn.Scalar("SELECT (SELECT l.unit_cost_cents" + Delivered + " ORDER BY l.id DESC LIMIT 1) FROM batches b WHERE b.id=@b", from)
                                ?? throw new HttpException(422, "batch did not come from this supplier", "wrong_supplier");
                            long left = conn.Long("SELECT (SELECT SUM(l.received_qty+l.free_qty)" + Delivered + ") FROM batches b WHERE b.id=@b", from)
                                - conn.Long(@"SELECT COALESCE(SUM(l.qty),0) FROM supplier_return_lines l
                                              JOIN supplier_returns r ON r.id=l.supplier_return_id
                                              WHERE r.supplier_id=@s AND l.batch_id=@b", from);
                            if (l.Qty > left)
                                throw new HttpException(422, $"this supplier can be sent back {left} unit(s) of this batch", "wrong_supplier");
                            cost = Convert.ToInt64(last);
                        }
                        // paid units go back first and only they are credited (OQ-220, OQ-221)
                        long free = Math.Max(0, l.Qty - Math.Max(0, l.FromDamaged ? batch.PaidDamaged : batch.Paid));
                        // damaged units are never reserved; the check and the change are one statement under the write lock
                        if (l.FromDamaged)
                        {
                            if (conn.Exec("UPDATE batches SET damaged_qty=damaged_qty-@q, damaged_free_qty=MIN(damaged_free_qty, damaged_qty-@q) WHERE id=@b AND damaged_qty>=@q",
                                    ("@q", l.Qty), ("@b", l.BatchId)) != 1)
                                throw new HttpException(409, "not enough damaged stock in the batch", "insufficient_stock");
                        }
                        // units held by an unpaid slip stay
                        else if (conn.Exec(@"UPDATE batches SET remaining_qty=remaining_qty-@q WHERE id=@b AND remaining_qty -
                                          COALESCE((SELECT SUM(sr.qty) FROM stock_reservations sr WHERE sr.batch_id=@b AND sr.released_at IS NULL),0) >= @q",
                                ("@q", l.Qty), ("@b", l.BatchId)) != 1)
                            throw new HttpException(409, "not enough unreserved stock in the batch", "insufficient_stock");
                        conn.Exec(@"INSERT INTO supplier_return_lines(supplier_return_id,item_id,batch_id,qty,unit_cost_cents,from_damaged,free_qty)
                                    VALUES(@r,@i,@b,@q,@c,@d,@f)", ("@r", id), ("@i", batch.Item), ("@b", l.BatchId), ("@q", l.Qty), ("@c", cost),
                            ("@d", l.FromDamaged ? 1 : 0), ("@f", free));
                        total = checked(total + cost * (l.Qty - free));
                    }
                    conn.Exec("UPDATE supplier_returns SET sr_no=@n, total_cents=@t WHERE id=@id", ("@n", $"SR{id:D6}"), ("@t", total), ("@id", id));
                    Audit.Write(conn, info.UserId, "supplier_return", "supplier_return", id,
                        after: new { supplier_id = req.SupplierId, reason = req.Reason, total_cents = total, lines = req.Lines });
                    result = ReturnNote(conn, id, StockAccess.Allowed(conn, info.UserId, info.Role));
                });
                return result;
            }
        }

        // ── GET /api/v1/supplier-returns/{id} ────────────────────────────────
        public static object GetReturn(RequestContext rc)
        {
            var info = rc.Auth("preparer", "owner");
            using (var conn = Db.Open()) return ReturnNote(conn, rc.RouteId(), StockAccess.Allowed(conn, info.UserId, info.Role));
        }

        private static SupplierReturnDto ReturnNote(SQLiteConnection conn, long id, bool cost)
        {
            var note = conn.Rows(@"SELECT r.id, r.sr_no, s.name, r.reason, r.note, r.issued_at, u.display_name, r.total_cents
                                   FROM supplier_returns r JOIN suppliers s ON s.id=r.supplier_id JOIN users u ON u.id=r.issued_by
                                   WHERE r.id=@id",
                r => new SupplierReturnDto
                {
                    Id = r.Int(0), SrNo = r.Str(1), Supplier = r.Str(2), Reason = r.Str(3), Note = r.Str(4),
                    IssuedAt = r.Str(5), IssuedBy = r.Str(6), TotalCents = cost ? r.Num(7) : (long?)null
                }, ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "return not found");
            note.Lines = conn.Rows(@"SELECT i.name, b.batch_no, b.expiry_date, l.qty, l.unit_cost_cents, l.from_damaged, l.free_qty
                                     FROM supplier_return_lines l JOIN items i ON i.id=l.item_id JOIN batches b ON b.id=l.batch_id
                                     WHERE l.supplier_return_id=@id ORDER BY l.id",
                r => new SupplierReturnItem { Name = r.Str(0), BatchNo = r.Str(1), ExpiryDate = r.Str(2), Qty = r.Int(3), UnitCostCents = cost ? r.Num(4) : (long?)null, FromDamaged = r.Int(5) == 1, FreeQty = r.Int(6) },
                ("@id", id));
            return note;
        }
    }
}
