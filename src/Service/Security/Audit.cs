using System;
using System.Data.SQLite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Madara.Service
{
    /// <summary>Append-only audit trail. Never pass PINs, tokens or patient data in here.</summary>
    public static class Audit
    {
        /// <summary>Far above any computer or phone name. A longer one is cut, so nobody can fill the disk with it.</summary>
        public const int MaxStation = 64;

        public static void Write(SQLiteConnection conn, int? userId, string action, string entityType,
                                 long? entityId = null, object before = null, object after = null, string station = null,
                                 string requestId = null)
        {
            conn.Exec(@"INSERT INTO audit_log(user_id,action,entity_type,entity_id,old_json,new_json,ip_or_station,request_id)
                        VALUES(@u,@a,@t,@i,@o,@n,@s,@r)",
                ("@u", userId), ("@a", action), ("@t", entityType), ("@i", entityId),
                ("@o", before == null ? null : JsonConvert.SerializeObject(before)),
                ("@n", after == null ? null : JsonConvert.SerializeObject(after)),
                ("@s", station?.Length > MaxStation ? station.Substring(0, MaxStation) : station), ("@r", requestId));
        }

        /// <summary>The optional request_id of a money request in its stored form; null when none was sent.</summary>
        public static string RequestId(string sent)
        {
            if (string.IsNullOrEmpty(sent)) return null;
            if (!Guid.TryParse(sent, out var guid)) throw new HttpException(400, "request_id must be a GUID");
            return guid.ToString("N");
        }

        /// <summary>
        /// The entry written by the request that carried this id, or null. Call inside the BEGIN IMMEDIATE transaction
        /// that writes the entry, so that a repeat arriving at the same moment waits and then finds it.
        /// </summary>
        public static (long EntityId, int UserId, JObject After, string At)? Earlier(SQLiteConnection conn, string action, string entityType, string requestId)
        {
            if (requestId == null) return null;
            var found = conn.Rows(@"SELECT entity_id, user_id, new_json, logged_at FROM audit_log INDEXED BY idx_audit_request
                                    WHERE request_id=@r AND entity_type=@t AND action=@a",
                r => (r.Num(0), r.Int(1), JObject.Parse(r.Str(2)), r.Str(3)),
                ("@t", entityType), ("@a", action), ("@r", requestId));
            return found.Count == 0 ? ((long, int, JObject, string)?)null : found[0];
        }
    }
}
