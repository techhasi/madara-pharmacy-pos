using System;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Reversing a paid in / out, and removing quotations, products, customers and users.</summary>
    public class RemovalTests : StaffTestBase
    {
        private static object Why => new { reason = "entered by mistake" };

        private int Shift(Session till) => (int)till.Get("shifts/current").Body["id"];

        private int Move(Session till, int shift, string type, long cents, string reason)
            => (int)till.Ok($"shifts/{shift}/cash-movements", new { type, amount_cents = cents, reason })["id"];

        private static long Expected(Session till, int shift)
            => (long)till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 0 })["expected_cash_cents"];

        [Fact]
        public void A_reversed_paid_in_or_out_cancels_out_in_the_drawer_the_close_and_the_profit()
        {
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            int shift = Shift(till);
            Move(till, shift, "paid_in", 10000, "float top up");
            int wrongExpense = Move(till, shift, "expense", 3000, "Electricity");
            int wrongIn = Move(till, shift, "paid_in", 700, "typed twice");
            Move(till, shift, "petty", 200, "Tea");

            var listed = owner.Get("cash-movements").Body["movements"];
            Assert.Equal(4, listed.Count());
            owner.Ok($"cash-movements/{wrongExpense}/reverse", Why);
            owner.Ok($"cash-movements/{wrongIn}/reverse", Why);
            Assert.Equal(2, owner.Get("cash-movements").Body["movements"].Count());
            Assert.Equal(200, (long)owner.Get("reports/profit-loss").Body["expenses_cents"]);
            // the originals are still there, each with its opposite
            Assert.Equal(6, T.Count("SELECT COUNT(*) FROM cash_movements"));

            var close = till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 9800 });
            Assert.Equal(9800, (long)close["expected_cash_cents"]);
            Assert.Equal(0, (long)close["variance_cents"]);
            Assert.Equal(10000, (long)close["paid_in_cents"]);
            Assert.Equal(0, (long)close["paid_out_cents"]);
            Assert.Equal(0, (long)close["expense_cents"]);
            Assert.Equal(200, (long)close["petty_cents"]);
            Assert.Equal(2, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='cash_movement_reverse'"));
        }

        [Fact]
        public void Only_the_owner_reverses_with_a_reason_once_and_never_in_a_closed_shift()
        {
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            int shift = Shift(till);
            int id = Move(till, shift, "paid_out", 500, "courier");
            int second = Move(till, shift, "paid_out", 900, "courier again");
            string path = $"cash-movements/{id}/reverse";

            Assert.Equal(403, till.Post(path, Why).Status);
            Assert.Equal(403, till.Get("cash-movements").Status);
            Assert.Equal(400, owner.Post(path, new { reason = " " }).Status);
            Assert.Equal(404, owner.Post("cash-movements/999/reverse", Why).Status);

            var body = new { reason = "wrong amount", request_id = Guid.NewGuid().ToString() };
            var made = owner.Ok(path, body);
            var again = owner.Ok(path, body);
            Assert.Equal((int)made["id"], (int)again["id"]);
            Assert.NotEqual(JTokenType.Null, again["already_saved_at"].Type);
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM cash_movements WHERE reverses_id={id}"));
            Assert.Equal("request_reused", owner.Post($"cash-movements/{second}/reverse", body).Code);
            Assert.Equal("already_reversed", owner.Post(path, Why).Code);
            Assert.Equal("not_reversible", owner.Post($"cash-movements/{(int)made["id"]}/reverse", Why).Code);

            till.Ok($"shifts/{shift}/close", new { counted_cash_cents = 0 });
            var refused = owner.Post($"cash-movements/{second}/reverse", Why);
            Assert.Equal(409, refused.Status);
            Assert.Equal("shift_closed", refused.Code);
            Assert.Empty(owner.Get("cash-movements").Body["movements"]);
            // a lost answer is asked again after the close: still the same entry
            Assert.Equal((int)made["id"], (int)owner.Ok(path, body)["id"]);
        }

        [Fact]
        public void Money_the_system_put_in_the_drawer_is_not_reversed_from_it()
        {
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            int shift = Shift(till);
            T.Sql($"INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id) VALUES({shift},'paid_in',400,'Pay later settlement CP000001',{owner.UserId})");

            Assert.Empty(owner.Get("cash-movements").Body["movements"]);
            var refused = owner.Post($"cash-movements/{T.Count("SELECT MAX(id) FROM cash_movements")}/reverse", Why);
            Assert.Equal("not_reversible", refused.Code);
            Assert.Equal(400, Expected(till, shift));
        }

        [Fact]
        public void A_removed_quotation_leaves_the_list_and_its_number_is_not_used_again()
        {
            var x = T.Stock(qty: 5);
            var assistant = T.Login("assistant", "A1");
            object quote = new { lines = new[] { new { item_id = x.Item, qty = 1 } } };
            var first = assistant.Ok("quotations", quote);
            string path = $"quotations/{first["id"]}/remove";

            Assert.Equal(403, T.Login("pharmacist", "P2").Post(path).Status);
            assistant.Ok(path);
            assistant.Ok(path);

            Assert.Empty(assistant.Get("quotations").Body["quotations"]);
            Assert.Equal(404, assistant.Get($"quotations/{first["id"]}").Status);
            Assert.Equal(404, assistant.Post("quotations/999/remove").Status);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM quotations"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='quotation_remove'"));
            Assert.NotEqual((string)first["quote_no"], (string)assistant.Ok("quotations", quote)["quote_no"]);
            Assert.Equal(5, T.Remaining(x));
        }

        [Fact]
        public void A_product_with_stock_or_on_order_is_not_removed()
        {
            var x = T.Stock(qty: 2);
            var owner = T.Login("owner", "O1");
            string path = $"items/{x.Item}/deactivate";

            Assert.Equal(403, T.Till("C1").Post(path).Status);
            Assert.Equal("has_stock", owner.Post(path).Code);
            T.Sql($"UPDATE batches SET remaining_qty=0, damaged_qty=1 WHERE id={x.Batch}");
            Assert.Equal("has_stock", owner.Post(path).Code);
            T.Sql($"UPDATE batches SET damaged_qty=0 WHERE id={x.Batch}");
            T.Sql($"INSERT INTO purchase_orders(supplier_id,status,created_by) VALUES(1,'draft',1)");
            T.Sql($"INSERT INTO purchase_order_lines(po_id,item_id,qty) VALUES(1,{x.Item},5)");
            Assert.Equal("order_open", owner.Post(path).Code);
            T.Sql("UPDATE purchase_orders SET status='cancelled'");

            owner.Ok(path);
            owner.Ok(path);

            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='item_deactivate'"));
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM items WHERE id={x.Item} AND active=0"));
            Assert.Empty(owner.Get("items/search?q=IT1").Body["items"]);
        }

        [Fact]
        public void A_removed_product_added_again_under_its_code_and_name_comes_back()
        {
            var owner = T.Login("owner", "O1");
            int id = (int)owner.Ok("items", new { code = "OLD1", name = "Old Balm" })["id"];
            owner.Ok($"items/{id}/deactivate");

            Assert.Equal(409, owner.Post("items", new { code = "OLD1", name = "Another medicine" }).Status);
            var back = owner.Ok("items", new { code = "old1", name = "old balm" });

            Assert.Equal(id, (int)back["id"]);
            Assert.True((bool)back["restored"]);
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM items WHERE id={id} AND active=1 AND name='Old Balm'"));
            Assert.Equal(409, owner.Post("items", new { code = "OLD1", name = "Old Balm" }).Status);
        }

        [Fact]
        public void A_customer_who_owes_nothing_is_removed_by_the_owner_and_comes_back_when_added_again()
        {
            var owner = T.Login("owner", "O1");
            var assistant = T.Login("assistant", "A1");
            var person = new { name = "Kamala Silva", phone = "0771234567", consent_history = true };
            int id = (int)owner.Ok("customers", person)["id"];
            string path = $"customers/{id}/deactivate";

            Assert.Equal(403, T.Till("C1").Post(path).Status);
            T.Sql($"INSERT INTO customer_ledger(customer_id,type,amount_cents,by_user_id) VALUES({id},'bill',500,1)");
            Assert.Equal("balance_open", owner.Post(path).Code);
            T.Sql("DELETE FROM customer_ledger");

            Assert.Equal(200, Put(owner, $"customers/{id}", new { credit_allowed = true, credit_limit_cents = 500000 }).Status);
            owner.Ok(path);

            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM customers WHERE id={id} AND active=0 AND anonymised_at IS NULL AND credit_allowed=0 AND credit_limit_cents=500000"));
            // the other way back, Owner settings, starts with pay later off too
            Assert.False((bool)Put(owner, $"customers/{id}", new { active = true }).Body["credit_allowed"]);
            owner.Ok(path);
            Assert.Equal(2, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='customer_deactivate'"));
            Assert.False(InAudit("Kamala"));
            Assert.Equal(409, assistant.Post("customers", person).Status);
            Assert.Equal(id, (int)owner.Ok("customers", person)["id"]);
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM customers WHERE id={id} AND active=1"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM customers"));
        }

        [Fact]
        public void A_restored_customer_keeps_what_was_stored_and_has_pay_later_off()
        {
            var owner = T.Login("owner", "O1");
            var full = new { name = "Sunil", phone = "0712223334", dob = "1970-05-06", address = "12 Temple Road", consent_history = true };
            int id = (int)owner.Ok("customers", full)["id"];
            Assert.Equal(200, Put(owner, $"customers/{id}", new { credit_allowed = true, credit_limit_cents = 500000, tier = "gold" }).Status);
            owner.Ok($"customers/{id}/deactivate");

            // the New customer form sends the boxes left empty
            var back = owner.Ok("customers", new { name = "sunil", phone = "0712223334", dob = "", address = "", consent_history = true });

            Assert.Equal(id, (int)back["id"]);
            Assert.True((bool)back["restored"]);
            Assert.Equal("1970-05-06", (string)back["dob"]);
            Assert.Equal("12 Temple Road", (string)back["address"]);
            Assert.Equal("gold", (string)back["tier"]);
            Assert.False((bool)back["credit_allowed"]);
            Assert.Equal(500000, (long)back["credit_limit_cents"]);
        }

        [Fact]
        public void Units_returned_to_stock_bring_a_removed_product_back()
        {
            var x = T.Stock(qty: 2);
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            var returned = Sell(till, x);
            var cancelled = Sell(till, x);
            owner.Ok($"items/{x.Item}/deactivate");
            bool Active() => T.Count($"SELECT active FROM items WHERE id={x.Item}") == 1;

            var note = Return(till, returned, x);

            Assert.True(Active());
            Assert.Equal("Medicine 1", (string)note["brought_back"].Single());
            Assert.Equal(1, T.Remaining(x));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='item_restore'"));

            T.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={x.Batch}");
            owner.Ok($"items/{x.Item}/deactivate");
            var cancel = owner.Ok($"bills/{cancelled["id"]}/cancel", new { reason = "wrong sale", return_to_stock = true });
            Assert.True(Active());
            Assert.Single(cancel["credit_note"]["brought_back"]);
        }

        [Fact]
        public void A_product_switched_off_for_sale_stays_off_when_units_come_back()
        {
            var x = T.Stock(qty: 5);
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            var returned = Sell(till, x);
            var cancelled = Sell(till, x);
            bool Active() => T.Count($"SELECT active FROM items WHERE id={x.Item}") == 1;
            Assert.Equal(200, Put(owner, $"items/{x.Item}", new { pack_size = 1, active = false }).Status);

            var note = Return(till, returned, x);
            var cancel = owner.Ok($"bills/{cancelled["id"]}/cancel", new { reason = "wrong sale", return_to_stock = true });

            Assert.False(Active());
            Assert.Equal(5, T.Remaining(x));
            Assert.Empty(note["brought_back"]);
            Assert.Equal("Medicine 1", (string)note["switched_off"].Single());
            Assert.Single(cancel["credit_note"]["switched_off"]);
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='item_restore'"));
        }

        [Fact]
        public void A_removed_product_stays_removed_through_an_edit_and_a_return_that_is_not_to_stock()
        {
            var x = T.Stock(qty: 1);
            var till = T.Till("C1");
            var owner = T.Login("owner", "O1");
            var bill = Sell(till, x);
            owner.Ok($"items/{x.Item}/deactivate");
            Assert.Equal(200, Put(owner, $"items/{x.Item}", new { pack_size = 1, active = false }).Status);

            var note = till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "damaged",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 1, unit_price_cents = 2500, return_stock = false } }
            });

            Assert.Empty(note["brought_back"]);
            Assert.Empty(note["switched_off"]);
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM items WHERE id={x.Item} AND active=0 AND removed_at IS NOT NULL"));
            // ticked and unticked again by hand, it is switched off, no longer removed
            Put(owner, $"items/{x.Item}", new { pack_size = 1, active = true });
            Put(owner, $"items/{x.Item}", new { pack_size = 1, active = false });
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM items WHERE id={x.Item} AND active=0 AND removed_at IS NULL"));
        }

        [Fact]
        public void A_removed_user_is_signed_out_and_the_same_person_added_again_comes_back()
        {
            var owner = T.Login("owner", "O1");
            var user = new { username = "nimal", display_name = "Nimal Perera", pin = "4321", roles = new[] { "cashier" } };
            int id = (int)owner.Ok("users", user)["id"];
            var nimal = T.Login("nimal", "C2", "4321");
            var shift = nimal.Post("shifts/open", new { opening_cash_cents = 0 });
            string path = $"users/{id}/deactivate";

            Assert.Equal(403, nimal.Post(path).Status);
            Assert.Equal("self", owner.Post($"users/{owner.UserId}/deactivate").Code);
            Assert.Equal("shift_open", owner.Post(path).Code);
            nimal.Ok($"shifts/{shift.Body["id"]}/close", new { counted_cash_cents = 0 });

            owner.Ok(path);

            Assert.Equal(401, nimal.Get("shifts/current").Status);
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='user_deactivate'"));
            Assert.Equal(0, T.Count("SELECT COUNT(*) FROM audit_log WHERE action='user_deactivate' AND COALESCE(old_json,new_json) IS NOT NULL"));
            Assert.Equal(409, owner.Post("users", new { username = "nimal", display_name = "Somebody Else", pin = "5555", roles = new[] { "cashier" } }).Status);

            var back = owner.Ok("users", new { username = "nimal", display_name = "nimal perera", pin = "5555", roles = new[] { "assistant" } });
            Assert.Equal(id, (int)back["id"]);
            T.Login("nimal", "C2", "5555");
            Assert.Equal(1, T.Count($"SELECT COUNT(*) FROM users WHERE id={id} AND active=1 AND role='assistant'"));
        }

        [Fact]
        public void An_old_database_gets_the_new_columns_once()
        {
            string schema;
            using (var s = typeof(RemovalTests).Assembly.GetManifestResourceStream("schema-v16.sql"))
            using (var r = new StreamReader(s)) schema = r.ReadToEnd();
            T.Stop();
            string db = Path.Combine(T.DataDir, "madara.db");
            foreach (var f in new[] { db, db + "-wal", db + "-shm" }) File.Delete(f);
            long Columns(SQLiteConnection c) => c.Long(@"SELECT (SELECT COUNT(*) FROM pragma_table_info('quotations') WHERE name IN ('removed_at','removed_by'))
                                                       + (SELECT COUNT(*) FROM pragma_table_info('items') WHERE name='removed_at')
                                                       + (SELECT COUNT(*) FROM pragma_table_info('cash_movements') WHERE name='reverses_id')");
            using (var c = new SQLiteConnection($"Data Source={db};Pooling=False"))
            {
                c.Open();
                foreach (var statement in Db.SplitSql(schema))
                    if (!statement.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase)) c.Exec(statement);
                c.Exec("INSERT INTO users(id,username,display_name,pin_hash,role) VALUES(1,'o','o','x','owner')");
                c.Exec("INSERT INTO shifts(id,opened_by,opening_cash_cents) VALUES(1,1,0)");
                c.Exec("INSERT INTO cash_movements(shift_id,type,amount_cents,reason,by_user_id) VALUES(1,'paid_in',5,'old',1)");
                c.Exec("INSERT INTO quotations(quote_no,created_by,valid_until,total_cents) VALUES('QT000001',1,'2030-01-01',5)");
                c.Exec("PRAGMA user_version = 16");
                Assert.Equal(0, Columns(c));
            }
            SQLiteConnection.ClearAllPools();

            T.Restart();
            T.Restart();

            Assert.Equal(4, T.Sql(Columns));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM sqlite_master WHERE name='idx_cash_movements_reverses'"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM cash_movements WHERE reverses_id IS NULL"));
            Assert.Equal(1, T.Count("SELECT COUNT(*) FROM quotations WHERE removed_at IS NULL"));
        }
    }
}
