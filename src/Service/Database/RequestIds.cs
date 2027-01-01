using System.Data;
using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// The indexed request id of money requests (QD-2). No user_version of its own: runs at every start and changes
    /// nothing the second time.
    /// </summary>
    internal static class RequestIds
    {
        internal static void Apply(SQLiteConnection conn)
        {
            using (var tx = conn.BeginTransaction(IsolationLevel.Serializable))
            {
                if (conn.Long("SELECT COUNT(*) FROM pragma_table_info('audit_log') WHERE name='request_id'") == 0)
                    conn.Exec("ALTER TABLE audit_log ADD COLUMN request_id TEXT");
                conn.Exec("CREATE INDEX IF NOT EXISTS idx_audit_request ON audit_log(request_id) WHERE request_id IS NOT NULL");
                tx.Commit();
            }
        }
    }
}