using System;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class PrescriptionHandler
    {
        // ── POST /api/v1/prescriptions ───────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("assistant", "preparer", "pharmacist", "owner");
            var req = rc.Required<CreatePrescriptionRequest>();
            if (string.IsNullOrWhiteSpace(req.PatientName)) throw new HttpException(400, "patient_name required");
            if (req.PatientAge < 0) throw new HttpException(400, "patient_age cannot be negative");
            if (req.Lines != null && req.Lines.Any(l => l == null)) throw new HttpException(400, "a line is empty");
            if (req.Lines != null && req.Lines.Any(l => l.DurationDays < 0)) throw new HttpException(400, "duration_days cannot be negative");
            byte[] name = Crypto.Encrypt(req.PatientName.Trim());
            byte[] notes = Crypto.Encrypt(req.Notes);

            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    id = conn.Insert(@"INSERT INTO prescriptions(patient_name_enc,patient_age,doctor_name,slmc_no,notes_enc,created_by)
                                       VALUES(@n,@a,@d,@s,@no,@u)",
                        ("@n", name), ("@a", req.PatientAge), ("@d", req.DoctorName), ("@s", req.SlmcNo), ("@no", notes), ("@u", info.UserId));
                    foreach (var l in req.Lines ?? Enumerable.Empty<PrescriptionLineRequest>())
                    {
                        if (conn.Scalar("SELECT id FROM items WHERE id=@i", ("@i", l.ItemId)) == null)
                            throw new HttpException(422, "item not found");
                        conn.Exec(@"INSERT INTO prescription_lines(prescription_id,item_id,dose,duration_days,instructions)
                                    VALUES(@p,@i,@d,@du,@ins)",
                            ("@p", id), ("@i", l.ItemId), ("@d", l.Dose), ("@du", l.DurationDays), ("@ins", l.Instructions));
                    }
                    Audit.Write(conn, info.UserId, "prescription_create", "prescription", id);   // no patient data
                });
                return new { id, created_at = conn.Text("SELECT created_at FROM prescriptions WHERE id=@id", ("@id", id)) };
            }
        }

        // ── POST /api/v1/prescriptions/{id}/delete ───────────────────────────
        /// <summary>
        /// Erases the patient, doctor, notes and medicines. The bare row stays, because sales name it; they then show
        /// "prescription deleted". The audit holds the reason and no patient data.
        /// </summary>
        public static object Delete(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            string reason = ReversalHandler.Reason(rc);
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var rx = conn.Rows("SELECT patient_name_enc, doctor_name FROM prescriptions WHERE id=@id AND deleted_at IS NULL",
                        r => new { Patient = Crypto.Decrypt((byte[])r.GetValue(0)), Doctor = r.Str(1) }, ("@id", id)).FirstOrDefault()
                        ?? throw new HttpException(404, "prescription not found");
                    if (new[] { rx.Patient, rx.Doctor }.Any(n => !string.IsNullOrWhiteSpace(n) && reason.IndexOf(n.Trim(), StringComparison.OrdinalIgnoreCase) >= 0))
                        throw new HttpException(400, "leave the patient's and the doctor's names out of the reason");
                    conn.Exec("DELETE FROM prescription_lines WHERE prescription_id=@id", ("@id", id));
                    conn.Exec(@"UPDATE prescriptions SET patient_name_enc=x'', patient_age=NULL, doctor_name=NULL, slmc_no=NULL, notes_enc=NULL,
                                deleted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now'), deleted_by=@u WHERE id=@id", ("@u", info.UserId), ("@id", id));
                    Audit.Write(conn, info.UserId, "prescription_delete", "prescription", id, after: new { reason });
                });
                return new { id };
            }
        }

        // ── GET /api/v1/prescriptions/{id} ───────────────────────────────────
        public static object Get(RequestContext rc)
        {
            var info = rc.Auth("pharmacist", "owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                var rx = conn.Rows(@"SELECT patient_name_enc,patient_age,doctor_name,slmc_no,notes_enc,created_at
                                     FROM prescriptions WHERE id=@id AND deleted_at IS NULL",
                    r => new
                    {
                        id,
                        patient_name = Crypto.Decrypt((byte[])r.GetValue(0)),
                        patient_age = r.IsDBNull(1) ? (int?)null : r.Int(1),
                        doctor_name = r.Str(2),
                        slmc_no = r.Str(3),
                        notes = r.IsDBNull(4) ? null : Crypto.Decrypt((byte[])r.GetValue(4)),
                        created_at = r.Str(5),
                        lines = conn.Rows(@"SELECT l.item_id,i.name,l.dose,l.duration_days,l.instructions
                                            FROM prescription_lines l JOIN items i ON i.id=l.item_id WHERE l.prescription_id=@id",
                            x => new { item_id = x.Int(0), name = x.Str(1), dose = x.Str(2), duration_days = x.Int(3), instructions = x.Str(4) },
                            ("@id", id))
                    }, ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "prescription not found");
                Audit.Write(conn, info.UserId, "prescription_read", "prescription", id);
                return rx;
            }
        }

        // ── GET /api/v1/prescriptions?slmc_no=&from=&to= ─────────────────────
        // The list carries no patient data, so nothing is decrypted.
        public static object List(RequestContext rc)
        {
            rc.Auth("pharmacist", "owner");
            string from = rc.Q("from"), to = rc.Q("to");
            if ((from != "" && !GrnHandler.IsDate(from)) || (to != "" && !GrnHandler.IsDate(to)))
                throw new HttpException(400, "dates must be yyyy-MM-dd");
            using (var conn = Db.Open())
                return new
                {
                    prescriptions = conn.Rows(@"SELECT id,doctor_name,slmc_no,created_at FROM prescriptions
                        WHERE deleted_at IS NULL AND (@s='' OR slmc_no=@s)
                          AND (@f='' OR date(created_at,'localtime')>=@f)
                          AND (@t='' OR date(created_at,'localtime')<=@t)
                        ORDER BY id DESC LIMIT 500",
                        r => new { id = r.Int(0), doctor_name = r.Str(1), slmc_no = r.Str(2), created_at = r.Str(3) },
                        ("@s", rc.Q("slmc_no").Trim()), ("@f", from), ("@t", to))
                };
        }
    }
}
