using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Madara.Service;
using Xunit;

namespace Madara.Tests
{
    /// <summary>
    /// Hunt 3: databases as earlier builds made them (docs/schema.sql of that build, in Fixtures), filled with a
    /// shop's data, then opened by this build.
    /// </summary>
    public class QaHunt3Migration : IDisposable
    {
        private readonly TestService _t = new TestService();

        public void Dispose() => _t.Dispose();

        private static string Fixture(int version)
        {
            using (var s = typeof(QaHunt3Migration).Assembly.GetManifestResourceStream($"schema-v{version}.sql"))
            using (var r = new StreamReader(s)) return r.ReadToEnd();
        }

        /// <summary>Puts an old database where the service will open it.</summary>
        private void Build(int version)
        {
            _t.Stop();
            string db = Path.Combine(_t.DataDir, "madara.db");
            foreach (var f in new[] { db, db + "-wal", db + "-shm" }) File.Delete(f);
            using (var conn = new SQLiteConnection($"Data Source={db};Foreign Keys=True"))
            {
                conn.Open();
                using (var tx = conn.BeginTransaction())
                {
                    foreach (var stmt in Db.SplitSql(Fixture(version)))
                        if (!stmt.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase)) conn.Exec(stmt);
                    Fill(conn, version);
                    conn.Exec("PRAGMA user_version = " + version);
                    tx.Commit();
                }
            }
            SQLiteConnection.ClearAllPools();
        }

        private const string Sinhala = "පැරසිටමෝල් ශ්‍රී 500mg";

        private static void Fill(SQLiteConnection c, int v)
        {
            string hash = Credentials.Hash("1111"), soon = TestService.Date(400);
            c.Exec("INSERT INTO users(id,username,display_name,pin_hash,role) VALUES(1,'owner','Owner',@h,'owner'),(2,'cashier','කැෂියර්',@h,'cashier')", ("@h", hash));
            c.Exec("INSERT INTO settings(key,value,updated_by) VALUES('shop_name','මදාරා ෆාමසි',1),('backup_keep_days','14',NULL)");
            c.Exec("INSERT INTO suppliers(id,name,phone) VALUES(1,'Old Supplier','0112223334')");
            c.Exec("INSERT INTO items(id,code,name,generic_name,pack_size) VALUES(1,'A1',@n,'Paracetamol',10),(2,'A2','Syrup',NULL,1)", ("@n", Sinhala));
            c.Exec("INSERT INTO item_barcodes(item_id,barcode) VALUES(1,'4791234567890')");
            c.Exec(@"INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents,margin_pct,allowed_discount_pct,created_by)
                     VALUES(1,200,333,300,100,500,1),(2,20000,31950,30000,0,0,1),(1,210,350,320,100,500,1)");
            c.Exec("INSERT INTO grns(id,supplier_id,invoice_no,invoice_date,received_by,status,received_at) VALUES(1,1,'INV-1','2026-12-01',1,'confirmed','2026-12-01T03:00:00.000Z')");
            c.Exec(@"INSERT INTO grn_lines(grn_id,item_id,batch_no,expiry_date,ordered_qty,received_qty,free_qty,unit_cost_cents,selling_price_cents,wholesale_price_cents)
                     VALUES(1,1,'L1',@e,100,100,10,200,333,300),(1,2,'L2',@e,20,20,0,20000,31950,30000)", ("@e", soon));
            // 110 received of item 1, 6 sold, 1 back = 105; 20 of item 2, 2 sold = 18
            c.Exec(@"INSERT INTO batches(id,item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents,supplier_id,grn_id)
                     VALUES(1,1,'L1',@e,110,105,200,1,1),(2,2,'L2',@e,20,18,20000,1,1)", ("@e", soon));
            c.Exec("INSERT INTO shifts(id,opened_by,opening_cash_cents,closed_by,closed_at,expected_cash_cents,counted_cash_cents,variance_cents) VALUES(1,2,1000,2,datetime('now'),2665,2665,0)");
            c.Exec("INSERT INTO shifts(id,opened_by,opening_cash_cents) VALUES(2,1,0)");
            c.Exec("INSERT INTO slips(id,slip_no,status,created_by,expires_at) VALUES(1,'SL000001','paid',2,datetime('now')),(2,'SL000002','paid',2,datetime('now')),(3,'SL000003','open',2,datetime('now','+1 day'))");
            c.Exec("INSERT INTO slip_lines(id,slip_id,item_id,batch_id,qty,unit_price_cents,line_total_cents) VALUES(1,1,1,1,5,333,1665),(2,2,2,2,2,31950,63900),(3,2,1,1,1,333,333),(4,3,1,1,4,350,1400)");
            c.Exec("INSERT INTO stock_reservations(batch_id,qty,slip_id,expires_at) VALUES(1,4,3,datetime('now','+1 day'))");
            string orderCols = v >= 2 ? ",order_no" : "", one = v >= 2 ? ",1" : "";
            c.Exec($@"INSERT INTO bills(id,bill_no,slip_id,shift_id,type,status,cashier_id,paid_at,gross_cents,net_cents,paid_cents,change_cents{orderCols})
                      VALUES(1,'BL000001',1,1,'normal','dispensed',2,datetime('now'),1665,1665,2000,335{one})");
            c.Exec($@"INSERT INTO bills(id,bill_no,slip_id,shift_id,type,status,cashier_id,paid_at,gross_cents,net_cents,paid_cents,change_cents{orderCols})
                      VALUES(2,'BL000002',2,2,'normal','paid',1,datetime('now'),64233,64233,64233,0{one})");
            if (v >= 4) c.Exec("UPDATE bills SET order_date=date('now','localtime'), order_no=id");
            c.Exec("INSERT INTO bill_lines(bill_id,slip_line_id,item_id,batch_id,qty,unit_price_cents,line_total_cents) VALUES(1,1,1,1,5,333,1665),(2,2,2,2,2,31950,63900),(2,3,1,1,1,333,333)");
            c.Exec("INSERT INTO bill_payments(bill_id,method,amount_cents) VALUES(1,'cash',2000),(2,'card',60000),(2,'cash',4233)");
            c.Exec("INSERT INTO credit_notes(id,cn_no,original_bill_id,reason,total_cents,issued_by) VALUES(1,'CN000001',1,'wrong',333,2)");
            c.Exec("INSERT INTO credit_note_lines(credit_note_id,item_id,batch_id,qty,unit_price_cents,return_stock) VALUES(1,1,1,1,333,1)");
            c.Exec("INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id) VALUES(1,'petty',0,'tea',2),(2,'paid_in',500,'float',1)");
            c.Exec("INSERT INTO prescriptions(id,patient_name_enc,patient_age,doctor_name,created_by) VALUES(1,@n,40,'Dr සිල්වා',1)", ("@n", Crypto.Encrypt("නිමල් පෙරේරා")));
            c.Exec("INSERT INTO prescription_lines(prescription_id,item_id,dose,duration_days) VALUES(1,1,'1x3',5)");
            c.Exec("INSERT INTO audit_log(user_id,action,entity_type,entity_id,new_json) VALUES(1,'bill_create','bill',1,'{}')");
            if (v >= 3) c.Exec("UPDATE users SET can_manage_stock=1 WHERE id=2");
            if (v >= 5)
            {
                c.Exec("INSERT INTO supplier_payments(id,supplier_id,amount_cents,method,paid_by) VALUES(1,1,100000,'cash',1)");
                c.Exec("INSERT INTO supplier_payment_allocations(payment_id,grn_id,amount_cents) VALUES(1,1,100000)");
                c.Exec("INSERT INTO quotations(id,quote_no,created_by,valid_until,total_cents) VALUES(1,'QT000001',1,'2027-02-01',350)");
                c.Exec("INSERT INTO quotation_lines(quotation_id,item_id,qty,unit_price_cents,line_total_cents) VALUES(1,1,1,350,350)");
            }
            if (v >= 6) c.Exec("INSERT INTO supplier_items(supplier_id,item_id,supplier_code,supplier_name) VALUES(1,1,'S-1','PARA')");
            if (v >= 10) c.Exec("UPDATE suppliers SET credit_limit_cents=5000000");
            if (v >= 15)
            {
                c.Exec("INSERT INTO customers(id,name_enc,phone_enc,phone_hash,consent_history,credit_allowed,credit_limit_cents,loyalty_points) VALUES(1,@n,@p,@h,1,1,100000,3)",
                    ("@n", Crypto.Encrypt("සුනිල්")), ("@p", Crypto.Encrypt("0771234567")), ("@h", Crypto.PhoneHash("0771234567")));
                c.Exec("INSERT INTO customer_ledger(customer_id,type,amount_cents,by_user_id) VALUES(1,'bill',5000,2),(1,'payment',-2000,2)");
                c.Exec("INSERT INTO loyalty_ledger(customer_id,type,points,bill_id,by_user_id) VALUES(1,'earn',3,1,2)");
                c.Exec("INSERT INTO insurers(id,name) VALUES(1,'Insurer')");
                c.Exec(@"INSERT INTO insurance_claims(id,claim_no,bill_id,insurer_id,member_no_enc,patient_enc,doctor_enc,print_count,created_by)
                         VALUES(1,'CL000001',1,1,@m,@n,NULL,2,1)", ("@m", Crypto.Encrypt("M-1")), ("@n", Crypto.Encrypt("Patient")));
                c.Exec("INSERT INTO purchase_orders(id,supplier_id,status,created_by) VALUES(1,1,'sent',1)");
                c.Exec("INSERT INTO purchase_order_lines(po_id,item_id,qty,unit_cost_cents) VALUES(1,1,50,200)");
                c.Exec("INSERT INTO stock_counts(id,name,scope,created_by) VALUES(1,'open count','all',1)");
                c.Exec("INSERT INTO stock_count_lines(count_id,batch_id,counted_qty,expected_qty,counted_by) VALUES(1,2,17,18,1)");
                c.Exec("INSERT INTO attendance(user_id,work_date,clock_in) VALUES(2,'2026-12-31','2026-12-31T03:00:00.000Z')");
                c.Exec("INSERT INTO bank_accounts(id,bank,account_name,account_no,created_by) VALUES(1,'BOC','Shop','1',1)");
                c.Exec("INSERT INTO cheques(direction,source_type,cheque_no,amount_cents,created_by) VALUES('received','manual','9',100,1)");
            }
        }

        private static Dictionary<string, (string[] Columns, List<string> Rows)> Keep(SQLiteConnection c,
            Dictionary<string, (string[] Columns, List<string> Rows)> columnsOf = null)
        {
            var tables = columnsOf == null
                ? Hunt3.Tables(c).ToDictionary(t => t, t => c.Rows($"SELECT name FROM pragma_table_info('{t}')", r => r.Str(0)).ToArray())
                : columnsOf.ToDictionary(t => t.Key, t => t.Value.Columns);
            return tables.ToDictionary(t => t.Key, t => (t.Value, c.Rows($"SELECT {string.Join(",", t.Value)} FROM {t.Key}", r =>
                string.Join("|", Enumerable.Range(0, r.FieldCount).Select(i =>
                    r.IsDBNull(i) ? "null" : r.GetValue(i) is byte[] b ? Convert.ToBase64String(b) : r.Str(i))))));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(6)]
        [InlineData(7)]
        [InlineData(8)]
        [InlineData(10)]
        [InlineData(15)]
        [InlineData(16)]
        public void An_old_shop_database_upgrades_keeps_every_figure_and_can_trade(int version)
        {
            Build(version);
            string db = Path.Combine(_t.DataDir, "madara.db");
            Dictionary<string, (string[] Columns, List<string> Rows)> before;
            using (var conn = new SQLiteConnection($"Data Source={db}"))
            {
                conn.Open();
                before = Keep(conn);
            }
            SQLiteConnection.ClearAllPools();
            _t.Restart();

            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            var after = _t.Sql(c => Keep(c, before));
            foreach (var table in before)
            {
                var rows = table.Value.Rows;
                // the untouched old default of the days backups are kept becomes the present one (OQ-260)
                if (table.Key == "settings") rows = rows.Where(r => !r.StartsWith("backup_keep_days|")).ToList();
                var lost = rows.Except(after[table.Key].Rows).ToList();
                Assert.True(lost.Count == 0, $"v{version} {table.Key} lost or changed: {string.Join(" // ", lost.Take(4))}");
                if (table.Key != "settings" && table.Key != "user_roles") Assert.Equal(rows.Count, after[table.Key].Rows.Count);
            }
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM user_roles"));
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM pragma_foreign_key_check"));
            Assert.Equal("ok", _t.Sql(c => c.Text("PRAGMA integrity_check")));
            if (version < 16) Assert.Equal(10, _t.Count("SELECT free_qty FROM batches WHERE id=1"));   // paid units go first

            // a second run of the upgrades changes nothing
            var once = _t.Sql(c => Hunt3.Dump(c).Concat(c.Rows("SELECT type||name||COALESCE(sql,'') FROM sqlite_master ORDER BY 1", r => r.Str(0))).ToList());
            _t.Restart();
            Assert.Equal(once, _t.Sql(c => Hunt3.Dump(c).Concat(c.Rows("SELECT type||name||COALESCE(sql,'') FROM sqlite_master ORDER BY 1", r => r.Str(0))).ToList()));

            // and the shop can carry on: the old names read back, the next numbers do not collide
            var owner = _t.Login("owner", "OWN", "1111");
            Assert.Equal(Sinhala, (string)owner.Get("bills/1").Body["lines"][0]["name"]);
            Assert.Equal("නිමල් පෙරේරා", (string)owner.Get("prescriptions/1").Body["patient_name"]);
            var slip = owner.Ok("slips", new { lines = new[] { TestService.Line((1, 1), 2, 350) } });
            if (_t.Count("SELECT COUNT(*) FROM shifts WHERE closed_at IS NULL AND opened_by=1") == 0) owner.Ok("shifts/open", new { opening_cash_cents = 0 });
            var bill = owner.Ok("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(700) });
            Assert.Equal("BL000003", (string)bill["bill_no"]);
            Assert.True((int)bill["order_no"] >= 1);
            owner.Ok("credit-notes", new { original_bill_id = 2, reason = "r", lines = new[] { new { item_id = 2, batch_id = 2, qty = 1, unit_price_cents = 31950, return_stock = true } } });
            Assert.Equal(200, owner.Get($"reports/sales?from={TestService.Date(-1)}&to={TestService.Date(0)}").Status);
            Assert.Equal(200, owner.Get("supplier-accounts").Status);
            Assert.Equal(103, _t.Count("SELECT remaining_qty FROM batches WHERE id=1"));
        }

        // ── fresh install and upgraded database have the same schema ─────────

        private static string Squash(string sql)
        {
            sql = Regex.Replace(sql ?? "", @"--[^\n]*", " ");
            sql = Regex.Replace(sql, @"\bIF NOT EXISTS\b", " ", RegexOptions.IgnoreCase);
            sql = Regex.Replace(sql, @"\s+", " ");
            return Regex.Replace(sql, @"\s*([(),=<>])\s*", "$1").Trim().ToUpperInvariant();
        }

        private static IEnumerable<string> Checks(string sql)
        {
            for (int at = sql.IndexOf("CHECK(", StringComparison.Ordinal); at >= 0; at = sql.IndexOf("CHECK(", at + 1, StringComparison.Ordinal))
            {
                int depth = 0, i = at + 5;
                do { if (sql[i] == '(') depth++; else if (sql[i] == ')') depth--; i++; } while (depth > 0);
                yield return sql.Substring(at, i - at);
            }
        }

        /// <summary>What matters of a schema, whatever order its columns were added in or how its SQL was laid out.</summary>
        private static List<string> Shape(SQLiteConnection c)
        {
            var shape = new List<string>();
            foreach (var t in Hunt3.Tables(c))
            {
                string sql = Squash(c.Text("SELECT sql FROM sqlite_master WHERE name=@t", ("@t", t)));
                shape.AddRange(c.Rows($"SELECT name,upper(type),\"notnull\",dflt_value,pk FROM pragma_table_info('{t}')",
                    r => $"{t} column {r.Str(0)} {r.Str(1)} notnull={r.Str(2)} default={r.Str(3)} pk={r.Str(4)}"));
                shape.AddRange(c.Rows($"SELECT \"from\",\"table\",\"to\",on_update,on_delete FROM pragma_foreign_key_list('{t}')",
                    r => $"{t} foreign key {r.Str(0)} -> {r.Str(1)}({r.Str(2)}) {r.Str(3)} {r.Str(4)}"));
                foreach (var index in c.Rows($"SELECT name,\"unique\",origin,partial FROM pragma_index_list('{t}')",
                             r => new { Name = r.Str(0), Unique = r.Str(1), Origin = r.Str(2), Partial = r.Str(3) }))
                {
                    var columns = c.Rows($"SELECT name FROM pragma_index_info('{index.Name}')", r => r.Str(0));
                    string where = index.Partial == "1" ? Squash(c.Text("SELECT sql FROM sqlite_master WHERE name=@n", ("@n", index.Name))) : "";
                    shape.Add($"{t} index {(index.Origin == "c" ? index.Name : index.Origin)} unique={index.Unique} ({string.Join(",", columns)}) {where}");
                }
                shape.AddRange(Checks(sql).Select(x => $"{t} {x}"));
                if (sql.Contains("COLLATE NOCASE")) shape.Add($"{t} nocase x{Regex.Matches(sql, "COLLATE NOCASE").Count}");
            }
            shape.AddRange(c.Rows("SELECT name,sql FROM sqlite_master WHERE type IN ('trigger','view')", r => $"trigger {r.Str(0)} {Squash(r.Str(1))}"));
            shape.Sort(StringComparer.Ordinal);
            return shape;
        }

        [Theory]
        [InlineData(1)]
        [InlineData(6)]
        [InlineData(7)]
        [InlineData(8)]
        [InlineData(10)]
        [InlineData(15)]
        [InlineData(16)]
        public void An_upgraded_database_has_the_same_schema_as_a_fresh_one(int version)
        {
            var fresh = _t.Sql(Shape);
            Build(version);
            _t.Restart();
            var upgraded = _t.Sql(Shape);
            var differences = fresh.Except(upgraded).Select(x => "fresh only: " + x)
                .Concat(upgraded.Except(fresh).Select(x => "upgraded only: " + x)).ToList();
            Assert.True(differences.Count == 0, $"v{version}:\n" + string.Join("\n", differences));
        }
    }
}
