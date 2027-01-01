using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Insurance claim bills made from a saved bill (US-44, OQ-96). Patient name, age and doctor are stored
    /// encrypted and never written to the audit log. The insurer list is from before OQ-96 and no claim uses it now.
    /// </summary>
    public static class ClaimHandler
    {
        private const int MaxField = 100, ListSize = 200;

        // ── GET /api/v1/insurers ─────────────────────────────────────────────
        public static object Insurers(RequestContext rc)
        {
            rc.Auth("cashier", "pharmacist", "owner");
            using (var conn = Db.Open())
                return new InsurerList
                {
                    Insurers = conn.Rows("SELECT id, name, active FROM insurers ORDER BY name",
                        r => new InsurerDto { Id = r.Int(0), Name = r.Str(1), Active = r.Num(2) == 1 })
                };
        }

        private static string Name(SQLiteConnection conn, InsurerDto req, long except)
        {
            string name = req.Name?.Trim() ?? "";
            if (name == "" || name.Length > MaxField) throw new HttpException(400, "type the insurer's name");
            if (conn.Long("SELECT COUNT(*) FROM insurers WHERE name=@n AND id<>@id", ("@n", name), ("@id", except)) > 0)
                throw new HttpException(409, "that insurer is already in the list");
            return name;
        }

        // ── POST /api/v1/insurers ────────────────────────────────────────────
        public static object AddInsurer(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<InsurerDto>();
            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    string name = Name(conn, req, 0);
                    id = conn.Insert("INSERT INTO insurers(name) VALUES(@n)", ("@n", name));
                    Audit.Write(conn, info.UserId, "insurer_create", "insurer", id, after: new { name });
                });
                return new { id };
            }
        }

        // ── PUT /api/v1/insurers/{id} ────────────────────────────────────────
        public static object UpdateInsurer(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            var req = rc.Required<InsurerDto>();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    if (conn.Long("SELECT COUNT(*) FROM insurers WHERE id=@id", ("@id", id)) == 0) throw new HttpException(404, "insurer not found");
                    string name = Name(conn, req, id);
                    conn.Exec("UPDATE insurers SET name=@n, active=@a WHERE id=@id", ("@n", name), ("@a", req.Active ? 1 : 0), ("@id", id));
                    Audit.Write(conn, info.UserId, "insurer_update", "insurer", id, after: new { name, active = req.Active });
                });
                return new { id };
            }
        }

        // ── POST /api/v1/claims ──────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("cashier", "pharmacist", "owner");
            var req = rc.Required<ClaimRequest>();
            string Required(string value, string what)
            {
                value = value?.Trim() ?? "";
                if (value == "") throw new HttpException(400, "enter the " + what);
                if (value.Length > MaxField) throw new HttpException(400, $"the {what} is too long");
                return value;
            }
            string patient = Required(req.PatientName, "patient's name"), doctor = Required(req.Doctor, "doctor's name");
            int age = req.PatientAge ?? throw new HttpException(400, "enter the patient's age");
            if (age < 0 || age > 130) throw new HttpException(400, "the patient's age must be 0 to 130");

            using (var conn = Db.Open())
            {
                ClaimDto claim = null;
                Db.WithImmediate(conn, () =>
                {
                    var bill = conn.Rows("SELECT id, status FROM bills WHERE id=@id OR bill_no=@n COLLATE NOCASE",
                        r => new { Id = r.Int(0), Status = r.Str(1) },
                        ("@id", req.BillId ?? 0), ("@n", req.BillId == null ? (req.BillNo ?? "").Trim() : "")).FirstOrDefault()
                        ?? throw new HttpException(404, "bill not found");
                    if (bill.Status != "paid" && bill.Status != "dispensed") throw new HttpException(409, "a claim cannot be made from a cancelled bill");
                    if (FullyReturned(conn, bill.Id)) throw new HttpException(409, "everything on this bill was returned; no claim bill can be made for it", "fully_returned");
                    var earlier = conn.Text("SELECT claim_no FROM insurance_claims WHERE bill_id=@b", ("@b", bill.Id));
                    if (earlier != null) throw new HttpException(409, "this bill already has claim " + earlier);

                    // counted from the deleted ones too, so a number is never given twice
                    long next = 1 + Math.Max(conn.Long("SELECT COALESCE(MAX(id),0) FROM insurance_claims"),
                        conn.Long("SELECT COALESCE(MAX(entity_id),0) FROM audit_log WHERE action='claim_delete'"));
                    string number = "CL" + next.ToString("000000");
                    long id = conn.Insert(@"INSERT INTO insurance_claims(id,claim_no,bill_id,patient_enc,age_enc,doctor_enc,created_by)
                                            VALUES(@id,@no,@b,@p,@a,@d,@u)",
                        ("@id", next), ("@no", number), ("@b", bill.Id), ("@p", Crypto.Encrypt(patient)),
                        ("@a", Crypto.Encrypt(age.ToString(CultureInfo.InvariantCulture))), ("@d", Crypto.Encrypt(doctor)), ("@u", info.UserId));
                    Audit.Write(conn, info.UserId, "claim_create", "claim", id, after: new { claim_no = number, bill_id = bill.Id });
                    claim = Load(conn, id);
                });
                return claim;
            }
        }

        // ── GET /api/v1/claims?q= ────────────────────────────────────────────
        /// <summary>The latest claims, or those of one claim or invoice number.</summary>
        public static object Find(RequestContext rc)
        {
            rc.Auth("cashier", "pharmacist", "owner");
            using (var conn = Db.Open())
                return new ClaimList
                {
                    Claims = conn.Rows(@"SELECT c.id FROM insurance_claims c JOIN bills b ON b.id=c.bill_id
                                         WHERE @q='' OR c.claim_no LIKE '%' || @q || '%' OR b.bill_no LIKE '%' || @q || '%'
                                         ORDER BY c.id DESC LIMIT " + ListSize, r => r.Int(0), ("@q", rc.Q("q").Trim()))
                        .Select(id => Load(conn, id)).ToList()
                };
        }

        // ── GET /api/v1/claims/{id} ──────────────────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("cashier", "pharmacist", "owner");
            using (var conn = Db.Open()) return Load(conn, rc.RouteId());
        }

        // ── POST /api/v1/claims/{id}/print ───────────────────────────────────
        /// <summary>Called once a page has gone to the printer, so that every later one is marked COPY.</summary>
        public static object Print(RequestContext rc)
        {
            var info = rc.Auth("cashier", "pharmacist", "owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                ClaimDto claim = null;
                Db.WithImmediate(conn, () =>
                {
                    claim = Load(conn, id);
                    if (claim.BillStatus == "cancelled") throw new HttpException(409, "the bill of this claim was cancelled");
                    if (claim.PrintCount == 0 && claim.FullyReturned)
                        throw new HttpException(409, "everything on this bill was returned; this claim was never printed and cannot be now", "fully_returned");
                    claim.Copy = claim.PrintCount > 0;
                    conn.Exec("UPDATE insurance_claims SET print_count=print_count+1 WHERE id=@id", ("@id", id));
                    claim.PrintCount++;
                    Audit.Write(conn, info.UserId, "claim_print", "claim", id, after: new { claim_no = claim.ClaimNo, copy = claim.Copy });
                });
                return claim;
            }
        }

        // ── POST /api/v1/claims/{id}/delete ──────────────────────────────────
        /// <summary>The claim row goes, with its encrypted patient details. The audit row holds no patient data.</summary>
        public static object Delete(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            string reason = rc.Required<CancelRequest>().Reason?.Trim() ?? "";
            if (reason == "") throw new HttpException(400, "reason required");
            if (reason.Length > MaxField) throw new HttpException(400, "the reason is too long");
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var bill = conn.Scalar("SELECT bill_id FROM insurance_claims WHERE id=@id", ("@id", id))
                               ?? throw new HttpException(404, "claim not found");
                    // the reason goes into the audit log, which never holds patient data
                    var claim = Load(conn, id);
                    if (new[] { claim.PatientName, claim.Doctor }.Any(n => !string.IsNullOrWhiteSpace(n) && reason.IndexOf(n.Trim(), StringComparison.OrdinalIgnoreCase) >= 0))
                        throw new HttpException(400, "leave the patient's and the doctor's names out of the reason");
                    conn.Exec("DELETE FROM insurance_claims WHERE id=@id", ("@id", id));
                    Audit.Write(conn, info.UserId, "claim_delete", "claim", id, after: new { bill_id = Convert.ToInt64(bill), reason });
                });
                return new { id };
            }
        }

        internal static bool FullyReturned(SQLiteConnection conn, long bill)
            => conn.Long(@"SELECT COALESCE(SUM(l.qty),0) FROM credit_note_lines l JOIN credit_notes c ON c.id=l.credit_note_id
                           WHERE c.original_bill_id=@b AND c.status<>'cancelled'", ("@b", bill))
               >= conn.Long("SELECT COALESCE(SUM(qty),0) FROM bill_lines WHERE bill_id=@b", ("@b", bill));

        private static ClaimDto Load(SQLiteConnection conn, long id)
        {
            var claim = conn.Rows(@"SELECT c.claim_no, c.created_at, c.patient_enc, c.age_enc, c.doctor_enc,
                                           b.id, b.bill_no, b.paid_at, b.status, b.gross_cents, b.net_cents, c.print_count,
                                           (SELECT COALESCE(SUM(total_cents),0) FROM credit_notes WHERE original_bill_id=b.id AND status<>'cancelled')
                                    FROM insurance_claims c JOIN bills b ON b.id=c.bill_id
                                    WHERE c.id=@id",
                r => new ClaimDto
                {
                    Id = (int)id, ClaimNo = r.Str(0), CreatedAt = r.Str(1),
                    PatientName = Crypto.Decrypt((byte[])r.GetValue(2)),
                    PatientAge = r.IsDBNull(3) ? (int?)null : int.Parse(Crypto.Decrypt((byte[])r.GetValue(3)), CultureInfo.InvariantCulture),
                    Doctor = r.IsDBNull(4) ? null : Crypto.Decrypt((byte[])r.GetValue(4)),
                    BillId = r.Int(5), BillNo = r.Str(6), BillDate = r.Str(7), BillStatus = r.Str(8),
                    GrossCents = r.Num(9), NetCents = r.Num(10), DiscountCents = r.Num(9) - r.Num(10),
                    PrintCount = r.Int(11), ReturnsCents = r.Num(12)
                }, ("@id", id)).FirstOrDefault() ?? throw new HttpException(404, "claim not found");
            claim.Lines = conn.Rows(@"SELECT i.name, l.qty, l.unit_price_cents, l.line_total_cents
                                      FROM bill_lines l JOIN items i ON i.id=l.item_id WHERE l.bill_id=@b ORDER BY l.id",
                r => new BillLineDto { Name = r.Str(0), Qty = r.Int(1), UnitPriceCents = r.Num(2), LineTotalCents = r.Num(3) },
                ("@b", claim.BillId));
            claim.FullyReturned = FullyReturned(conn, claim.BillId);
            claim.Shop = SettingsHandler.ShopDetails(conn);
            return claim;
        }
    }
}
