using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// US-30: cheques given and received, bank accounts and deposits. Owner only, but a preparer may list the cheques
    /// and mark one not paid (stored as 'bounced'), which puts its amount back onto the account it paid (OQ-151).
    /// No other status change touches a balance.
    /// </summary>
    internal static class ChequeHandler
    {
        private const long MaxCents = 1_000_000_000_000;
        private const int MaxPage = 2000;
        // the cheques still to be dealt with come first, so the first page holds the work to do however old the register
        private const string Order = "CASE WHEN c.status IN ('pending','deposited') THEN 0 ELSE 1 END, c.due_date IS NULL, c.due_date, c.id";
        private static readonly string[] Statuses = { "pending", "deposited", "cleared", "bounced", "cancelled" };

        // ── GET /api/v1/cheques?direction=&status=&due_days=&limit=&offset=&show= ──
        public static object List(RequestContext rc)
        {
            var info = rc.Auth("owner", "preparer");
            string direction = rc.Q("direction"), status = rc.Q("status");
            if (direction != "" && direction != "given" && direction != "received") throw new HttpException(400, "direction must be given or received");
            if (status != "" && !Statuses.Contains(status)) throw new HttpException(400, "unknown status");
            int days = -1;
            if (rc.Q("due_days") != "" && (!int.TryParse(rc.Q("due_days"), out days) || days < 0 || days > 3650))
                throw new HttpException(400, "due_days must be 0 to 3650");
            // without a limit every cheque is sent, as before paging
            int limit = 0, offset = 0;
            if (rc.Q("limit") != "" && (!int.TryParse(rc.Q("limit"), out limit) || limit < 1 || limit > MaxPage))
                throw new HttpException(400, "limit must be 1 to " + MaxPage);
            if (rc.Q("offset") != "" && (!int.TryParse(rc.Q("offset"), out offset) || offset < 0)) throw new HttpException(400, "invalid offset");
            if (limit == 0 && offset > 0) throw new HttpException(400, "offset needs a limit");
            // the page holding this cheque, whatever the offset; one the filters leave out changes nothing
            long show = 0;
            if (rc.Q("show") != "" && (!long.TryParse(rc.Q("show"), out show) || show < 1 || limit == 0))
                throw new HttpException(400, "show needs a cheque id and a limit");

            using (var conn = Db.Open())
            {
                Sync(conn, info.UserId);
                // still to be dealt with and due by then; a cheque with no date recorded may be banked any day
                string until = days < 0 ? null : SalesReportHandler.Iso(DateTime.Today.AddDays(days));
                const string Where = @"WHERE (@d='' OR c.direction=@d) AND (@s='' OR c.status=@s)
                                         AND (@u IS NULL OR (c.status IN ('pending','deposited') AND (c.due_date IS NULL OR c.due_date<=@u)))";
                var p = new (string, object)[] { ("@d", direction), ("@s", status), ("@u", until), ("@limit", limit), ("@offset", offset), ("@show", show) };
                var result = new ChequeListDto();
                // one read transaction, so the page, the count and the totals are of the same moment
                using (conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
                {
                    if (show > 0)
                    {
                        long place = conn.Long("SELECT COALESCE((SELECT n FROM (SELECT c.id AS id, ROW_NUMBER() OVER (ORDER BY " + Order +
                                               ") AS n FROM cheques c " + Where + ") WHERE id=@show), 0)", p);
                        if (place > 0) p[4] = ("@offset", offset = checked((int)((place - 1) / limit * limit)));
                    }
                    result.Offset = offset;
                    result.Open = checked((int)conn.Long("SELECT COUNT(*) FROM cheques c " + Where + " AND c.status IN ('pending','deposited')", p));
                    result.Cheques = Load(conn, Where, limit == 0 ? "" : " LIMIT @limit OFFSET @offset", p);
                    result.Total = limit == 0 ? result.Cheques.Count : checked((int)conn.Long("SELECT COUNT(*) FROM cheques c " + Where, p));
                    // the money still open, over every cheque that passes the filters; one of a cancelled bill is not open
                    foreach (var sum in conn.Rows(@"SELECT c.direction, SUM(c.amount_cents) FROM cheques c " + Where + @"
                                 AND c.status IN ('pending','deposited') AND NOT (c.source_type='bill_payment' AND EXISTS(
                                     SELECT 1 FROM bill_payments x JOIN bills b ON b.id=x.bill_id JOIN slips s ON s.id=b.slip_id
                                     WHERE x.id=c.source_id AND b.status='cancelled'))
                             GROUP BY c.direction", r => new { Direction = r.Str(0), Cents = r.Num(1) }, p))
                        if (sum.Direction == "received") result.ReceivedCents = sum.Cents;
                        else result.GivenCents = sum.Cents;
                }
                return result;
            }
        }

        /// <summary>Adds the cheques of payments recorded elsewhere. UNIQUE(source) makes running it again harmless.</summary>
        private static void Sync(SQLiteConnection conn, int user)
        {
            Db.WithImmediate(conn, () =>
            {
                int added = conn.Exec(@"INSERT OR IGNORE INTO cheques(direction,source_type,source_id,cheque_no,due_date,amount_cents,created_by,created_at)
                                        SELECT 'given','supplier_payment',id,cheque_no,cheque_date,amount_cents,paid_by,paid_at
                                        FROM supplier_payments WHERE method='cheque' AND id NOT IN " + ReversalHandler.Ids("supplier_payment"));
                // a bill payment records only a reference: no bank or cheque date (OQ-150)
                added += conn.Exec(@"INSERT OR IGNORE INTO cheques(direction,source_type,source_id,cheque_no,amount_cents,created_by,created_at)
                                     SELECT 'received','bill_payment',p.id,p.reference,p.amount_cents,b.cashier_id,b.paid_at
                                     FROM bill_payments p JOIN bills b ON b.id=p.bill_id WHERE p.method='cheque' AND p.amount_cents>0");
                // pay later settlements belong to another package and may not be there
                if (Has(conn, "customer_payments", "id", "method", "amount_cents", "cheque_no", "cheque_date", "bank"))
                {
                    // who took it and when; without those columns, whoever reads the register now
                    string by = Has(conn, "customer_payments", "received_by") ? "COALESCE(received_by,@u)" : "@u";
                    string at = Has(conn, "customer_payments", "paid_at") ? "paid_at" : "NULL";
                    added += conn.Exec($@"INSERT OR IGNORE INTO cheques(direction,source_type,source_id,cheque_no,bank,due_date,amount_cents,created_by,created_at)
                                          SELECT 'received','customer_payment',id,cheque_no,bank,cheque_date,amount_cents,{by},
                                                 COALESCE({at}, strftime('%Y-%m-%dT%H:%M:%fZ','now'))
                                          FROM customer_payments WHERE method='cheque' AND amount_cents>0
                                            AND id NOT IN {ReversalHandler.Ids("customer_payment")}", ("@u", user));
                }
                if (added > 0) Audit.Write(conn, user, "cheque_import", "cheque", after: new { added });
            });
        }

        private static bool Has(SQLiteConnection conn, string table, params string[] columns)
        {
            var there = conn.Rows("SELECT name FROM pragma_table_info(@t)", r => r.Str(0), ("@t", table));
            return columns.All(c => there.Contains(c, StringComparer.OrdinalIgnoreCase));
        }

        private static List<ChequeDto> Load(SQLiteConnection conn, string where, string page, params (string, object)[] args)
        {
            // customer names are encrypted and their tables belong to another package
            bool customers = Has(conn, "customers", "id", "name_enc");
            bool onBills = customers && Has(conn, "bills", "customer_id");
            bool onPayments = customers && Has(conn, "customer_payments", "id", "customer_id");
            string Name(string sql, int id) => conn.Scalar(sql, ("@id", id)) is byte[] blob ? Crypto.Decrypt(blob) : null;

            var rows = conn.Rows(@"SELECT c.id, c.direction, c.source_type, c.source_id, c.cheque_no, c.bank, c.due_date, c.amount_cents,
                                          c.status, COALESCE(c.closed_on, c.deposited_on), u.display_name, c.note, c.party_enc,
                                          (SELECT reason FROM reversals v WHERE v.kind=CASE c.source_type WHEN 'manual' THEN 'cheque' ELSE c.source_type END
                                             AND v.source_id=CASE c.source_type WHEN 'manual' THEN c.id ELSE c.source_id END)
                                   FROM cheques c LEFT JOIN users u ON u.id=COALESCE(c.closed_by, c.deposited_by) " + where +
                                 " ORDER BY " + Order + page,
                r => new
                {
                    Source = r.IsDBNull(3) ? 0 : r.Int(3), Party = r.IsDBNull(12) ? null : (byte[])r.GetValue(12), Reversed = r.Str(13),
                    Cheque = new ChequeDto
                    {
                        Id = r.Int(0), Direction = r.Str(1), SourceType = r.Str(2), ChequeNo = r.Str(4), Bank = r.Str(5), DueDate = r.Str(6),
                        AmountCents = r.Num(7), Status = r.Str(8), StatusDate = r.Str(9), StatusBy = r.Str(10), Details = r.Str(11)
                    }
                }, args);

            foreach (var row in rows)
            {
                var c = row.Cheque;
                string source = null;
                if (c.SourceType == "manual") c.Party = row.Party == null ? null : Crypto.Decrypt(row.Party);
                else if (c.SourceType == "supplier_payment")
                {
                    c.Party = conn.Text(@"SELECT COALESCE(NULLIF(p.payee,''), s.name) FROM supplier_payments p
                                          JOIN suppliers s ON s.id=p.supplier_id WHERE p.id=@id", ("@id", row.Source));
                    source = $"Supplier payment SP{row.Source:D6}";
                }
                else if (c.SourceType == "bill_payment")
                {
                    var bill = conn.Rows(@"SELECT b.id, b.bill_no, b.status, s.buyer_name FROM bill_payments p JOIN bills b ON b.id=p.bill_id
                                           JOIN slips s ON s.id=b.slip_id WHERE p.id=@id",
                        r => new { Id = r.Int(0), No = r.Str(1), Status = r.Str(2), Buyer = r.Str(3) }, ("@id", row.Source)).FirstOrDefault();
                    if (bill != null)
                    {
                        c.Party = (onBills ? Name("SELECT u.name_enc FROM bills b JOIN customers u ON u.id=b.customer_id WHERE b.id=@id", bill.Id) : null)
                                  ?? bill.Buyer;
                        c.BillCancelled = bill.Status == "cancelled";
                        source = "Bill " + bill.No + (c.BillCancelled ? " (cancelled)" : "");
                    }
                }
                else
                {
                    if (onPayments) c.Party = Name("SELECT u.name_enc FROM customer_payments p JOIN customers u ON u.id=p.customer_id WHERE p.id=@id", row.Source);
                    source = "Pay later settlement";
                }
                c.Details = string.Join(" - ", new[] { row.Reversed == null ? null : "Reversed: " + row.Reversed, source, c.Details }.Where(x => !string.IsNullOrEmpty(x)));
            }
            return rows.Select(r => r.Cheque).ToList();
        }

        // ── POST /api/v1/cheques (a received cheque entered by hand) ─────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<ChequeRequest>();
            string party = req.Party?.Trim(), number = req.ChequeNo?.Trim();
            if (string.IsNullOrEmpty(party) || string.IsNullOrEmpty(number)) throw new HttpException(400, "who it is from and the cheque number are needed");
            if (!GrnHandler.IsDate(req.DueDate)) throw new HttpException(400, "the cheque date must be yyyy-MM-dd");
            if (req.AmountCents <= 0 || req.AmountCents > MaxCents) throw new HttpException(400, "amount must be more than zero");

            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    id = conn.Insert(@"INSERT INTO cheques(direction,source_type,party_enc,cheque_no,bank,due_date,amount_cents,note,created_by)
                                       VALUES('received','manual',@p,@n,@b,@d,@a,@o,@u)",
                        ("@p", Crypto.Encrypt(party)), ("@n", number), ("@b", req.Bank?.Trim()), ("@d", req.DueDate),
                        ("@a", req.AmountCents), ("@o", req.Note?.Trim()), ("@u", info.UserId));
                    // the name stays out of the audit log
                    Audit.Write(conn, info.UserId, "cheque_create", "cheque", id,
                        after: new { cheque_no = number, due_date = req.DueDate, amount_cents = req.AmountCents });
                });
                return new { id };
            }
        }

        // ── POST /api/v1/cheques/{id}/status ─────────────────────────────────
        public static object SetStatus(RequestContext rc)
        {
            var info = rc.Auth("owner", "preparer");
            int id = rc.RouteId();
            var req = rc.Required<ChequeStatusRequest>();
            bool notPaid = req.Status == "bounced";
            if (!notPaid && !info.HasRole("owner")) throw new HttpException(403, "forbidden");
            if (!Statuses.Contains(req.Status) || req.Status == "pending")
                throw new HttpException(400, "status must be deposited, cleared, bounced or cancelled");
            string date = Date(req.Date), reason = req.Note?.Trim();
            if (notPaid && string.IsNullOrEmpty(reason)) throw new HttpException(400, "reason required");
            if (notPaid && reason.Length > 100) throw new HttpException(400, "the reason is too long");
            string account = null;

            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    long? deposit = null;
                    var cheque = conn.Rows("SELECT direction, amount_cents FROM cheques WHERE id=@id",
                        r => new { Direction = r.Str(0), Amount = r.Num(1) }, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "cheque not found");
                    // a received cheque goes into one of the shop's accounts; a given one is banked by the supplier
                    if (req.Status == "deposited" && cheque.Direction == "received")
                        deposit = AddDeposit(conn, info.UserId,
                            req.AccountId ?? throw new HttpException(400, "choose the bank account it was deposited into"),
                            date, "cheque", cheque.Amount, null, req.Note?.Trim(), new[] { id });
                    Move(conn, info.UserId, id, req.Status, date, deposit, reason);
                    if (!notPaid) return;
                    // a removed supplier has no account to show it on; adding the supplier again brings it back
                    if (conn.Long(@"SELECT COUNT(*) FROM cheques c JOIN supplier_payments p ON p.id=c.source_id JOIN suppliers s ON s.id=p.supplier_id
                                    WHERE c.id=@id AND c.source_type='supplier_payment' AND s.active=0", ("@id", id)) > 0)
                        throw new HttpException(409, "this supplier was removed; add it again first", "supplier_removed");
                    account = ReversalHandler.NotPaid(conn, info.UserId, id, reason);
                });
                return new { id, status = req.Status, account };
            }
        }

        /// <summary>pending -> deposited -> cleared; bounced from either; only a pending cheque is cancelled.</summary>
        private static void Move(SQLiteConnection conn, int user, int id, string to, string date, long? deposit, string note)
        {
            string from = conn.Text("SELECT status FROM cheques WHERE id=@id", ("@id", id)) ?? throw new HttpException(404, "cheque not found");
            bool allowed = to == "deposited" ? from == "pending" : to == "cleared" ? from == "deposited"
                         : to == "bounced" ? from == "pending" || from == "deposited" : from == "pending";
            if (!allowed) throw new HttpException(409, $"a {from} cheque cannot be marked {to}", "wrong_status");
            if (to == "deposited" && conn.Long(@"SELECT COUNT(*) FROM cheques c JOIN bill_payments p ON p.id=c.source_id JOIN bills b ON b.id=p.bill_id
                                                 WHERE c.id=@id AND c.source_type='bill_payment' AND b.status='cancelled'", ("@id", id)) > 0)
                throw new HttpException(422, "the bill of this cheque was cancelled; it cannot be deposited", "bill_cancelled");
            if ((to == "cleared" || to == "bounced") &&
                conn.Text("SELECT deposited_on FROM cheques WHERE id=@id", ("@id", id)) is string banked && string.CompareOrdinal(date, banked) < 0)
                throw new HttpException(400, "the date is before the cheque was deposited (" + banked + ")");
            conn.Exec(to == "deposited"
                    ? "UPDATE cheques SET status=@s, deposited_on=@d, deposited_by=@u, deposit_id=@dep, note=COALESCE(@n,note) WHERE id=@id"
                    : "UPDATE cheques SET status=@s, closed_on=@d, closed_by=@u, note=COALESCE(@n,note) WHERE id=@id",
                ("@s", to), ("@d", date), ("@u", user), ("@dep", deposit), ("@n", string.IsNullOrEmpty(note) ? null : note), ("@id", id));
            Audit.Write(conn, user, "cheque_status", "cheque", id, new { status = from }, new { status = to, date, deposit_id = deposit });
        }

        /// <summary>Today when empty; a status or deposit cannot be dated in the future.</summary>
        private static string Date(string given)
        {
            string date = string.IsNullOrWhiteSpace(given) ? Db.Today : given.Trim();
            if (!GrnHandler.IsDate(date) || string.CompareOrdinal(date, Db.Today) > 0)
                throw new HttpException(400, "date must be yyyy-MM-dd and not in the future");
            return date;
        }

        // ── GET, POST /api/v1/bank-accounts ──────────────────────────────────
        public static object Accounts(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
                return new BankAccountsDto
                {
                    Accounts = conn.Rows(@"SELECT a.id, a.bank, a.branch, a.account_name, a.account_no,
                                                  COALESCE((SELECT SUM(amount_cents) FROM bank_deposits d WHERE d.account_id=a.id
                                                             AND d.id NOT IN (SELECT source_id FROM reversals WHERE kind='bank_deposit')),0)
                                                - COALESCE((SELECT SUM(c.amount_cents) FROM cheques c JOIN bank_deposits d ON d.id=c.deposit_id
                                                            WHERE d.account_id=a.id AND c.status='bounced'),0)
                                           FROM bank_accounts a WHERE a.active=1 ORDER BY a.bank COLLATE NOCASE, a.account_no",
                        r => new BankAccountDto { Id = r.Int(0), Bank = r.Str(1), Branch = r.Str(2), AccountName = r.Str(3), AccountNo = r.Str(4), DepositedCents = r.Num(5) })
                };
        }

        public static object CreateAccount(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<BankAccountDto>();
            string bank = req.Bank?.Trim(), name = req.AccountName?.Trim(), number = req.AccountNo?.Trim();
            if (string.IsNullOrEmpty(bank) || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(number))
                throw new HttpException(400, "bank, account name and account number are needed");
            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    var removed = conn.Scalar("SELECT id FROM bank_accounts WHERE bank=@b COLLATE NOCASE AND account_no=@n AND active=0",
                        ("@b", bank), ("@n", number));
                    if (removed != null)
                    {
                        id = Convert.ToInt64(removed);
                        conn.Exec("UPDATE bank_accounts SET active=1, branch=@r, account_name=@a WHERE id=@id", ("@r", req.Branch?.Trim()), ("@a", name), ("@id", id));
                        Audit.Write(conn, info.UserId, "bank_account_restore", "bank_account", id, after: new { bank, account_no = number });
                        return;
                    }
                    if (conn.Scalar("SELECT id FROM bank_accounts WHERE bank=@b COLLATE NOCASE AND account_no=@n", ("@b", bank), ("@n", number)) != null)
                        throw new HttpException(409, "this account is already listed");
                    id = conn.Insert("INSERT INTO bank_accounts(bank,branch,account_name,account_no,created_by) VALUES(@b,@r,@a,@n,@u)",
                        ("@b", bank), ("@r", req.Branch?.Trim()), ("@a", name), ("@n", number), ("@u", info.UserId));
                    Audit.Write(conn, info.UserId, "bank_account_create", "bank_account", id, after: new { bank, account_no = number });
                });
                return new { id };
            }
        }

        // ── POST /api/v1/bank-accounts/{id}/deactivate ───────────────────────
        /// <summary>Takes an account off the list. Its deposits stay; adding the same number again brings it back.</summary>
        public static object DeactivateAccount(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    if (conn.Exec("UPDATE bank_accounts SET active=0 WHERE id=@id AND active=1", ("@id", id)) == 0)
                        throw new HttpException(404, "bank account not found");
                    Audit.Write(conn, info.UserId, "bank_account_deactivate", "bank_account", id);
                });
                return new { id };
            }
        }

        // ── GET, POST /api/v1/bank-deposits ──────────────────────────────────
        public static object Deposits(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
                return new BankDepositsDto
                {
                    Deposits = conn.Rows(@"SELECT d.id, d.deposit_date, a.bank || ' - ' || a.account_no, d.method,
                                                  d.amount_cents - COALESCE((SELECT SUM(amount_cents) FROM cheques c
                                                                             WHERE c.deposit_id=d.id AND c.status='bounced'),0),
                                                  (SELECT COUNT(*) FROM cheques c WHERE c.deposit_id=d.id), d.slip_no, d.note, u.display_name,
                                                  (SELECT reason FROM reversals WHERE kind='bank_deposit' AND source_id=d.id)
                                           FROM bank_deposits d JOIN bank_accounts a ON a.id=d.account_id JOIN users u ON u.id=d.created_by
                                           ORDER BY d.deposit_date DESC, d.id DESC",
                        r => new BankDepositDto
                        {
                            Id = r.Int(0), Date = r.Str(1), Account = r.Str(2), Method = r.Str(3), AmountCents = r.Num(4),
                            Cheques = r.Int(5), SlipNo = r.Str(6), Note = r.IsDBNull(9) ? r.Str(7) : "REVERSED: " + r.Str(9), By = r.Str(8), Reversed = !r.IsDBNull(9)
                        })
                };
        }

        public static object Deposit(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<BankDepositRequest>();
            bool cheque = req.Method == "cheque";
            if (!cheque && req.Method != "cash") throw new HttpException(400, "method must be cash or cheque");
            var ids = req.ChequeIds ?? new List<int>();
            if (cheque && (ids.Count == 0 || ids.Distinct().Count() != ids.Count)) throw new HttpException(400, "choose the cheques, each once");
            if (!cheque && ids.Count > 0) throw new HttpException(400, "a cash deposit has no cheques");
            if (!cheque && (req.AmountCents <= 0 || req.AmountCents > MaxCents)) throw new HttpException(400, "amount must be more than zero");
            string date = Date(req.Date);

            using (var conn = Db.Open())
            {
                long id = 0, amount = 0;
                Db.WithImmediate(conn, () =>
                {
                    amount = cheque ? 0 : req.AmountCents;
                    foreach (int c in ids)
                    {
                        var row = conn.Rows("SELECT direction, amount_cents FROM cheques WHERE id=@id",
                            r => new { Direction = r.Str(0), Amount = r.Num(1) }, ("@id", c)).FirstOrDefault()
                            ?? throw new HttpException(422, "cheque not found");
                        if (row.Direction != "received") throw new HttpException(422, "only received cheques are deposited");
                        amount = checked(amount + row.Amount);
                    }
                    id = AddDeposit(conn, info.UserId, req.AccountId, date, req.Method, amount, req.SlipNo?.Trim(), req.Note?.Trim(), ids);
                    foreach (int c in ids) Move(conn, info.UserId, c, "deposited", date, id, null);
                });
                return new { id, amount_cents = amount };
            }
        }

        /// <summary>Writes the deposit row; the caller holds the write transaction and moves the cheques.</summary>
        private static long AddDeposit(SQLiteConnection conn, int user, int account, string date, string method, long amount,
                                       string slip, string note, IEnumerable<int> cheques)
        {
            if (conn.Scalar("SELECT id FROM bank_accounts WHERE id=@a AND active=1", ("@a", account)) == null)
                throw new HttpException(422, "bank account not found");
            long id = conn.Insert(@"INSERT INTO bank_deposits(account_id,deposit_date,method,amount_cents,slip_no,note,created_by)
                                    VALUES(@a,@d,@m,@c,@s,@n,@u)",
                ("@a", account), ("@d", date), ("@m", method), ("@c", amount), ("@s", slip), ("@n", note), ("@u", user));
            Audit.Write(conn, user, "bank_deposit_create", "bank_deposit", id,
                after: new { account_id = account, date, method, amount_cents = amount, cheque_ids = cheques });
            return id;
        }
    }
}
