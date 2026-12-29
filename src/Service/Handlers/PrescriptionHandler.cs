using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class PrescriptionHandler
    {
        // ── POST /api/v1/prescriptions ───────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("assistant","preparer","pharmacist","owner");
            var req  = rc.Body<CreatePrescriptionRequest>();
            if (req == null || string.IsNullOrWhiteSpace(req.PatientName)) throw new HttpException(400, "patient_name required");

            byte[] nameEnc  = Crypto.Encrypt(req.PatientName);
            byte[] notesEnc = Crypto.Encrypt(req.Notes);

            using (var conn = Db.Open())
            {
                long pId = 0;
                string createdAt = null;
                Db.WithImmediate(conn, tx =>
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"INSERT INTO prescriptions(patient_name_enc,patient_age,doctor_name,slmc_no,notes_enc,created_by)
                                            VALUES(@n,@a,@d,@s,@no,@u); SELECT last_insert_rowid();";
                        cmd.Parameters.Add(new SQLiteParameter("@n",  nameEnc));
                        cmd.Parameters.Add(new SQLiteParameter("@a",  (object)req.PatientAge ?? DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@d",  (object)req.DoctorName ?? DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@s",  (object)req.SlmcNo ?? DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@no", (object)notesEnc ?? (object)DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@u",  info.UserId));
                        pId = (long)cmd.ExecuteScalar();
                    }

                    if (req.Lines != null)
                    {
                        foreach (var l in req.Lines)
                        {
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.Transaction = tx;
                                cmd.CommandText = @"INSERT INTO prescription_lines(prescription_id,item_id,dose,duration_days,instructions)
                                                    VALUES(@p,@i,@d,@du,@ins)";
                                cmd.Parameters.Add(new SQLiteParameter("@p",   pId));
                                cmd.Parameters.Add(new SQLiteParameter("@i",   l.ItemId));
                                cmd.Parameters.Add(new SQLiteParameter("@d",   (object)l.Dose ?? DBNull.Value));
                                cmd.Parameters.Add(new SQLiteParameter("@du",  l.DurationDays));
                                cmd.Parameters.Add(new SQLiteParameter("@ins", (object)l.Instructions ?? DBNull.Value));
                                cmd.ExecuteNonQuery();
                            }
                        }
                    }

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT created_at FROM prescriptions WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", pId));
                        createdAt = (string)cmd.ExecuteScalar();
                    }
                });
                return new { id = pId, created_at = createdAt };
            }
        }

        // ── GET /api/v1/prescriptions/{id} ───────────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("pharmacist","owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"SELECT id,patient_name_enc,patient_age,doctor_name,slmc_no,notes_enc,created_at
                                        FROM prescriptions WHERE id=@id";
                    cmd.Parameters.Add(new SQLiteParameter("@id", id));
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read()) throw new HttpException(404, "prescription not found");
                        string patientName = r.IsDBNull(1) ? null : Crypto.Decrypt((byte[])r[1]);
                        string notes       = r.IsDBNull(5) ? null : Crypto.Decrypt((byte[])r[5]);
                        return new {
                            id = r.GetInt32(0), patient_name = patientName,
                            patient_age = r.IsDBNull(2) ? (int?)null : r.GetInt32(2),
                            doctor_name = r.IsDBNull(3) ? null : r.GetString(3),
                            slmc_no     = r.IsDBNull(4) ? null : r.GetString(4),
                            notes, created_at = r.IsDBNull(6) ? null : r.GetString(6)
                        };
                    }
                }
            }
        }
    }
}
