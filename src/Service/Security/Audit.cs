using System.Data.SQLite;
using Newtonsoft.Json;

namespace Madara.Service
{
    /// <summary>Append-only audit trail. Never pass PINs, tokens or patient data in here.</summary>
    public static class Audit
    {
        public static void Write(SQLiteConnection conn, int? userId, string action, string entityType,
                                 long? entityId = null, object before = null, object after = null, string station = null)
        {
            conn.Exec(@"INSERT INTO audit_log(user_id,action,entity_type,entity_id,old_json,new_json,ip_or_station)
                        VALUES(@u,@a,@t,@i,@o,@n,@s)",
                ("@u", userId), ("@a", action), ("@t", entityType), ("@i", entityId),
                ("@o", before == null ? null : JsonConvert.SerializeObject(before)),
                ("@n", after == null ? null : JsonConvert.SerializeObject(after)),
                ("@s", station));
        }
    }
}
