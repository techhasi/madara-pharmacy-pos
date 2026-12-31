using System;
using System.Data;
using System.Data.SQLite;
using System.Linq;

namespace Madara.Service
{
    /// <summary>
    /// Owner answers of 2026-12-31 (user_version 16): claim bills carry only patient, doctor and age; free units are
    /// kept apart from paid ones. Runs at every start and changes nothing the second time.
    /// </summary>
    internal static class Upgrade16
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                bool Missing(string table, string column)
                    => conn.Long("SELECT COUNT(*) FROM pragma_table_info(@t) WHERE name=@c", ("@t", table), ("@c", column)) == 0;

                // SQLite cannot drop NOT NULL, so the table is rebuilt; the old rows and their insurer details are kept
                if (Missing("insurance_claims", "age_enc"))
                {
                    conn.Exec(@"CREATE TABLE insurance_claims_new (
                        id            INTEGER PRIMARY KEY,
                        claim_no      TEXT    NOT NULL UNIQUE,
                        bill_id       INTEGER NOT NULL UNIQUE REFERENCES bills(id),
                        insurer_id    INTEGER REFERENCES insurers(id),
                        member_no_enc BLOB,
                        patient_enc   BLOB    NOT NULL,
                        age_enc       BLOB,
                        doctor_enc    BLOB,
                        print_count   INTEGER NOT NULL DEFAULT 0,
                        created_by    INTEGER NOT NULL REFERENCES users(id),
                        created_at    TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                    conn.Exec(@"INSERT INTO insurance_claims_new(id,claim_no,bill_id,insurer_id,member_no_enc,patient_enc,doctor_enc,
                                    print_count,created_by,created_at)
                                SELECT id,claim_no,bill_id,insurer_id,member_no_enc,patient_enc,doctor_enc,print_count,created_by,created_at
                                FROM insurance_claims");
                    conn.Exec("DROP TABLE insurance_claims");
                    conn.Exec("ALTER TABLE insurance_claims_new RENAME TO insurance_claims");
                }

                // the free units a batch has taken in; a new database already has the column from schema.sql
                if (Missing("batches", "free_qty"))
                {
                    conn.Exec("ALTER TABLE batches ADD COLUMN free_qty INTEGER NOT NULL DEFAULT 0 CHECK (free_qty >= 0)");
                    BackfillFree(conn);
                }

                // the same trigger as docs/schema.sql: whatever takes units out, the free figure never exceeds what is left
                conn.Exec(@"CREATE TRIGGER IF NOT EXISTS trg_batches_free_qty AFTER UPDATE OF remaining_qty ON batches
WHEN NEW.free_qty > NEW.remaining_qty
BEGIN UPDATE batches SET free_qty = NEW.remaining_qty WHERE id = NEW.id; END");

                // the same table as docs/schema.sql
                conn.Exec(@"CREATE TABLE IF NOT EXISTS free_receipts (
                    id                INTEGER PRIMARY KEY,
                    item_id           INTEGER NOT NULL REFERENCES items(id),
                    batch_id          INTEGER NOT NULL REFERENCES batches(id),
                    supplier_id       INTEGER NOT NULL REFERENCES suppliers(id),
                    rep_name          TEXT,
                    qty               INTEGER NOT NULL CHECK (qty > 0),
                    replaces_batch_id INTEGER REFERENCES batches(id),
                    note              TEXT,
                    received_by       INTEGER NOT NULL REFERENCES users(id),
                    received_at       TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_free_receipts_batch ON free_receipts(batch_id)");
                if (conn.Long("PRAGMA user_version") < 16) conn.Exec("PRAGMA user_version = 16");
                tx.Commit();
            }
        }

        private class Move { public long Change, Free; }

        /// <summary>
        /// The bonus units still in each batch, with paid units gone first (OQ-220). The batch's movements are walked
        /// back from what is on the shelf now: at no earlier moment can more have been free than the units there plus
        /// the bonus received later. A batch whose movements do not add up to its stock gets none (OQ-223).
        /// </summary>
        private static void BackfillFree(SQLiteConnection conn)
        {
            const string lines = @" FROM grn_lines l JOIN grns g ON g.id=l.grn_id
                WHERE g.status='confirmed' AND l.item_id=b.item_id AND l.batch_no=b.batch_no AND l.expiry_date=b.expiry_date";
            var batches = conn.Rows("SELECT b.id, b.remaining_qty, b.received_qty, (SELECT SUM(l.free_qty)" + lines + "), " +
                                    "(SELECT SUM(l.received_qty+l.free_qty)" + lines + ") FROM batches b",
                    r => new { Id = r.Num(0), Remaining = r.Num(1), Received = r.Num(2), Free = r.Num(3), Delivered = r.Num(4) })
                .Where(b => b.Free > 0).ToList();
            foreach (var batch in batches)
            {
                // newest first. Bills are timed to the second, so all are compared by the second; within one, receipts and
                // then units coming in are taken as the later ones, which gives the lower figure
                var moves = conn.Rows(@"
                    SELECT l.received_qty+l.free_qty AS change, l.free_qty AS free, 1 AS receipt,
                           datetime(COALESCE((SELECT MAX(a.logged_at) FROM audit_log a
                                     WHERE a.entity_type='grn' AND a.entity_id=g.id AND a.action='grn_confirm'), g.received_at)) AS at
                    FROM batches b JOIN grn_lines l ON l.item_id=b.item_id AND l.batch_no=b.batch_no AND l.expiry_date=b.expiry_date
                         JOIN grns g ON g.id=l.grn_id WHERE b.id=@b AND g.status='confirmed'
                    UNION ALL SELECT -l.qty, 0, 0, datetime(x.paid_at) FROM bill_lines l JOIN bills x ON x.id=l.bill_id WHERE l.batch_id=@b
                    UNION ALL SELECT l.qty, 0, 0, datetime(c.issued_at) FROM credit_note_lines l JOIN credit_notes c ON c.id=l.credit_note_id
                              WHERE l.batch_id=@b AND l.return_stock=1
                    UNION ALL SELECT qty_change, 0, 0, datetime(adjusted_at) FROM stock_adjustments WHERE batch_id=@b
                    UNION ALL SELECT -l.qty, 0, 0, datetime(r.issued_at) FROM supplier_return_lines l
                              JOIN supplier_returns r ON r.id=l.supplier_return_id WHERE l.batch_id=@b AND l.from_damaged=0
                    ORDER BY at DESC, receipt DESC, change DESC",
                    r => new Move { Change = r.Num(0), Free = r.Num(1) }, ("@b", batch.Id));

                long there = batch.Remaining, later = 0, free = Math.Min(batch.Free, batch.Remaining);
                bool addsUp = true;
                foreach (var move in moves)
                {
                    there -= move.Change;
                    later += move.Free;
                    addsUp &= there >= 0;
                    free = Math.Min(free, there + later);
                }
                // before the first movement: only what came in some other way, such as an import
                addsUp &= there == batch.Received - batch.Delivered;
                if (addsUp && free > 0) conn.Exec("UPDATE batches SET free_qty=@f WHERE id=@b", ("@f", free), ("@b", batch.Id));
            }
        }
    }
}
