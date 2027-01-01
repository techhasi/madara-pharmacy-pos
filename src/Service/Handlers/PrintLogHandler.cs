using System;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Reprints other than bill receipts and claim copies, which have their own endpoints (OQ-213): who, when and what,
    /// listed under "reprint" in the exception report.
    /// </summary>
    internal static class PrintLogHandler
    {
        // ── POST /api/v1/print-log ───────────────────────────────────────────
        public static object Post(RequestContext rc)
        {
            var info = rc.Auth();
            var req = rc.Required<PrintLogRequest>();
            using (var conn = Db.Open())
            {
                bool again = false;
                Db.WithImmediate(conn, () =>
                {
                    var (key, reference, what, copy) = Find(conn, info, req);
                    again = copy || (key != null && conn.Long(@"SELECT COUNT(*) FROM audit_log WHERE entity_type='print'
                                                                AND json_extract(new_json,'$.key')=@k", ("@k", key)) > 0);
                    Audit.Write(conn, info.UserId, again ? "print_again" : "print_first", "print",
                        after: new { key, reference, what = what + (again ? " printed again" : " printed") });
                });
                return new { again };
            }
        }

        /// <summary>
        /// What was printed, from the records and never from text the screen lets people edit. Copy is true for a
        /// document that is only sent here when printed again; a null key is never counted as a reprint.
        /// </summary>
        private static (string Key, string Reference, string What, bool Copy) Find(SQLiteConnection conn, TokenInfo info, PrintLogRequest req)
        {
            string reference = req.Reference?.Trim();
            void Only(params string[] roles)
            {
                if (!info.HasRole(roles)) throw new HttpException(403, "forbidden");
            }
            void Exists(string sql)
            {
                if (conn.Long(sql, ("@r", reference)) == 0) throw new HttpException(404, "there is nothing with that number");
            }
            (string, string, string, bool) Document(string what, bool copy) => (req.Kind + "|" + reference, reference, what, copy);

            switch (req.Kind)
            {
                case "label": break;
                case "quotation":
                    Only("assistant", "preparer", "cashier", "owner");
                    Exists("SELECT COUNT(*) FROM quotations WHERE quote_no=@r");
                    return Document("Quotation", true);
                case "supplier_return":
                    Only("preparer", "owner");
                    Exists("SELECT COUNT(*) FROM supplier_returns WHERE sr_no=@r");
                    return Document("Supplier return note", true);
                case "purchase_order":
                    StockAccess.DemandPurchasing(conn, info);
                    Exists("SELECT COUNT(*) FROM purchase_orders WHERE printf('PO%06d', id)=@r");
                    return Document("Purchase order", false);
                case "grn":
                    StockAccess.DemandPurchasing(conn, info);
                    Exists("SELECT COUNT(*) FROM grns WHERE CAST(id AS TEXT)=@r AND status='confirmed'");
                    return Document("GRN number", false);
                case "day_summary":
                    Only("owner");
                    if (!DateTime.TryParseExact(reference, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                        throw new HttpException(400, "reference must be a date");
                    return Document("Day summary", false);
                default: throw new HttpException(400, "unknown kind");
            }

            Only("assistant", "preparer", "pharmacist", "owner");
            if (req.BillLineId > 0)
            {
                var line = conn.Rows(@"SELECT l.item_id, l.batch_id, i.name, b.bill_no FROM bill_lines l
                                       JOIN items i ON i.id=l.item_id JOIN bills b ON b.id=l.bill_id WHERE l.id=@l",
                    r => new { Item = r.Int(0), Batch = r.Int(1), Name = r.Str(2), Bill = r.Str(3) }, ("@l", req.BillLineId)).FirstOrDefault()
                    ?? throw new HttpException(404, "bill line not found");
                return ($"label|{line.Item}|{line.Batch}|{req.BillLineId}", line.Bill, "Dosage label for " + line.Name, false);
            }
            if (req.ItemId > 0)
            {
                string name = conn.Text("SELECT name FROM items WHERE id=@i", ("@i", req.ItemId))
                              ?? throw new HttpException(404, "item not found");
                // no bill line to tell one customer's label from the next: the same product on the same day is one label
                return ($"label|{req.ItemId}|{Db.Today}", null, "Dosage label for " + name, false);
            }
            string medicine = req.Medicine?.Trim();
            if (string.IsNullOrEmpty(medicine) || medicine.Length > 200) throw new HttpException(400, "medicine required");
            return (null, null, "Dosage label for " + medicine, false);
        }
    }
}
