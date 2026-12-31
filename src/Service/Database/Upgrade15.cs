using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// WP-E: message outbox, attendance, commission, targets and insurance claims (user_version 15).
    /// Runs at every start and changes nothing the second time, whatever order the packages were merged in.
    /// </summary>
    internal static class Upgrade15
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                // the same tables as the WP-E section of docs/schema.sql
                conn.Exec(@"CREATE TABLE IF NOT EXISTS outbox_messages (
                    id              INTEGER PRIMARY KEY,
                    channel         TEXT    NOT NULL CHECK (channel IN ('sms','whatsapp')),
                    kind            TEXT    NOT NULL CHECK (kind IN ('message','promotion','refill','closing')),
                    customer_id     INTEGER REFERENCES customers(id),
                    phone_enc       BLOB    NOT NULL,
                    body_enc        BLOB    NOT NULL,
                    for_date        TEXT,
                    status          TEXT    NOT NULL DEFAULT 'queued' CHECK (status IN ('queued','sending','sent','failed','cancelled')),
                    attempts        INTEGER NOT NULL DEFAULT 0,
                    last_error      TEXT,
                    next_attempt_at TEXT,
                    created_by      INTEGER REFERENCES users(id),
                    created_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    sent_at         TEXT)");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_outbox_status ON outbox_messages(status, next_attempt_at)");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS attendance (
                    id                INTEGER PRIMARY KEY,
                    user_id           INTEGER NOT NULL REFERENCES users(id),
                    work_date         TEXT    NOT NULL,
                    clock_in          TEXT    NOT NULL,
                    clock_out         TEXT,
                    station           TEXT,
                    corrected_by      INTEGER REFERENCES users(id),
                    corrected_at      TEXT,
                    correction_reason TEXT)");
                conn.Exec("CREATE UNIQUE INDEX IF NOT EXISTS idx_attendance_open ON attendance(user_id, work_date) WHERE clock_out IS NULL");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_attendance_date ON attendance(work_date, user_id)");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS staff_commission (
                    user_id    INTEGER PRIMARY KEY REFERENCES users(id),
                    rate_bps   INTEGER NOT NULL CHECK (rate_bps BETWEEN 0 AND 10000),
                    updated_by INTEGER REFERENCES users(id),
                    updated_at TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                // user_id 0 is the whole shop
                conn.Exec(@"CREATE TABLE IF NOT EXISTS sales_targets (
                    month        TEXT    NOT NULL,
                    user_id      INTEGER NOT NULL,
                    amount_cents INTEGER NOT NULL CHECK (amount_cents >= 0),
                    updated_by   INTEGER REFERENCES users(id),
                    updated_at   TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
                    PRIMARY KEY (month, user_id))");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS insurers (
                    id         INTEGER PRIMARY KEY,
                    name       TEXT    NOT NULL UNIQUE COLLATE NOCASE,
                    active     INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1)),
                    created_at TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                conn.Exec(@"CREATE TABLE IF NOT EXISTS insurance_claims (
                    id            INTEGER PRIMARY KEY,
                    claim_no      TEXT    NOT NULL UNIQUE,
                    bill_id       INTEGER NOT NULL UNIQUE REFERENCES bills(id),
                    insurer_id    INTEGER NOT NULL REFERENCES insurers(id),
                    member_no_enc BLOB    NOT NULL,
                    patient_enc   BLOB    NOT NULL,
                    doctor_enc    BLOB,
                    print_count   INTEGER NOT NULL DEFAULT 0,
                    created_by    INTEGER NOT NULL REFERENCES users(id),
                    created_at    TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')))");
                conn.Exec("INSERT OR IGNORE INTO settings(key,value,updated_by) VALUES('owner_phone','',NULL)");
                conn.Exec("INSERT OR IGNORE INTO settings(key,value,updated_by) VALUES('non_moving_days','90',NULL)");
                if (conn.Long("PRAGMA user_version") < 15) conn.Exec("PRAGMA user_version = 15");
                tx.Commit();
            }
        }
    }
}
