using System;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>US-33: counting batches, reviewing the differences and posting them as adjustments.</summary>
    public sealed class StockCountTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private Session Owner() => _t.Login("owner", "O1");

        private static int New(Session s, string scope = "all", string rack = null, int? supplier = null)
            => (int)s.Ok("stock-counts", new { name = "Year end", scope, rack, supplier_id = supplier })["id"];

        private static Reply Put(Session s, int count, params object[] lines) => s.Send("PUT", $"/api/v1/stock-counts/{count}/lines", new { lines });

        /// <summary>The stamp the counting list gives a batch.</summary>
        private string Seen(Session s, int count, (int Item, int Batch) x)
        {
            string batchNo = _t.Sql(c => Madara.Service.Db.Text(c, $"SELECT batch_no FROM batches WHERE id={x.Batch}"));
            return (string)s.Get($"stock-counts/{count}/batches?q={batchNo}").Body["batches"].Single(b => (int)b["batch_id"] == x.Batch)["seen"];
        }

        private void Count(Session s, int count, (int Item, int Batch) x, int qty)
        {
            var r = Put(s, count, new { batch_id = x.Batch, counted_qty = qty, seen = Seen(s, count, x) });
            Assert.True(r.Status == 200, r.Body.ToString());
        }

        private static string Reviewed(Session s, int count) => (string)s.Get($"stock-counts/{count}?review=true").Body["revision"];

        private static Reply TryPost(Session s, int count, string revision) => s.Post($"stock-counts/{count}/post", new { revision });

        private static JObject Post(Session s, int count) => s.Ok($"stock-counts/{count}/post", new { revision = Reviewed(s, count) });

        /// <summary>A slip holds the units, then the cashier takes the money. Returns the first answer that refused.</summary>
        private static Reply Sell(Session till, (int Item, int Batch) x, int qty)
        {
            var slip = till.Post("slips", new { lines = new[] { TestService.Line(x, qty) } });
            return slip.Status != 201 ? slip
                : till.Post("bills", new { slip_id = (int)slip.Body["id"], payments = TestService.Cash(2500 * qty) });
        }

        [Fact] public void Posting_adjusts_what_differs_and_leaves_the_rest()
        {
            var short2 = _t.Stock(qty: 10);
            var over = _t.Stock(qty: 5);
            var right = _t.Stock(qty: 7);
            var notCounted = _t.Stock(qty: 3);
            var owner = Owner();
            int count = New(owner);
            Count(owner, count, short2, 8);
            Count(owner, count, over, 6);
            Count(owner, count, right, 7);
            Assert.Equal(10, _t.Remaining(short2));         // counting changes nothing

            var result = Post(owner, count);
            Assert.Equal(2, (int)result["posted"]);
            Assert.Equal(1, (int)result["unchanged"]);
            Assert.Equal("posted", (string)result["status"]);
            Assert.Equal(8, _t.Remaining(short2));
            Assert.Equal(6, _t.Remaining(over));
            Assert.Equal(7, _t.Remaining(right));
            Assert.Equal(3, _t.Remaining(notCounted));
            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM stock_adjustments WHERE reason='counted'"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='stock_count_post'"));
            Assert.Equal("count_closed", TryPost(owner, count, Reviewed(owner, count)).Code);      // never twice
            Assert.Equal(409, Put(owner, count, new { batch_id = right.Batch, counted_qty = 1 }).Status);
        }

        [Fact] public void Units_sold_after_the_count_are_not_put_back()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            int count = New(owner);
            Count(owner, count, x, 9);      // one is missing
            Assert.Equal(201, Sell(_t.Till("C1"), x, 4).Status);
            Post(owner, count);
            Assert.Equal(5, _t.Remaining(x));
        }

        [Fact] public void Posting_refuses_figures_saved_after_the_review()
        {
            var a = _t.Stock(qty: 10);
            var b = _t.Stock(qty: 10);
            var owner = Owner();
            var phone = _t.Login("preparer", "P1");
            int count = New(owner);
            Count(owner, count, a, 9);
            string reviewed = Reviewed(owner, count);

            Count(phone, count, b, 2);      // another counter saves after the review
            var r = TryPost(owner, count, reviewed);
            Assert.Equal(409, r.Status);
            Assert.Equal("count_changed", r.Code);
            reviewed = Reviewed(owner, count);
            Count(phone, count, a, 8);      // and recounts a line already reviewed
            Assert.Equal("count_changed", TryPost(owner, count, reviewed).Code);
            Assert.Equal("count_changed", TryPost(owner, count, null).Code);
            Assert.Equal(10, _t.Remaining(a));
            Assert.Equal(10, _t.Remaining(b));

            Post(owner, count);
            Assert.Equal(8, _t.Remaining(a));
            Assert.Equal(2, _t.Remaining(b));
        }

        [Fact] public void A_sale_between_listing_and_saving_adds_no_phantom_stock()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            int count = New(owner);
            string seen = Seen(owner, count, x);                       // 10 are counted
            Assert.Equal(201, Sell(_t.Till("C1"), x, 2).Status);       // 2 are sold before the figure is saved

            var r = Put(owner, count, new { batch_id = x.Batch, counted_qty = 10, seen });
            Assert.Equal(409, r.Status);
            Assert.Equal("stock_moved", r.Code);
            Assert.Equal("stock_moved", Put(owner, count, new { batch_id = x.Batch, counted_qty = 10 }).Code);     // no stamp
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_count_lines"));

            Count(owner, count, x, 8);      // counted again
            var line = owner.Get($"stock-counts/{count}?review=true").Body["lines"][0];
            Assert.True((bool)line["sold_during_count"]);
            Post(owner, count);
            Assert.Equal(8, _t.Remaining(x));
        }

        [Theory] [InlineData("post")] [InlineData("cancel")]
        public void A_partly_posted_count_closes_as_posted(string how)
        {
            var held = _t.Stock(qty: 10);
            var free = _t.Stock(qty: 10);
            var owner = Owner();
            _t.Login("assistant", "S1").Ok("slips", new { lines = new[] { TestService.Line(held, 2) } });
            int count = New(owner);
            Count(owner, count, held, 8);
            Count(owner, count, free, 9);
            Assert.Equal("open", (string)Post(owner, count)["status"]);

            if (how == "post")
            {
                Assert.Equal(200, Put(owner, count, new { batch_id = held.Batch, counted_qty = (int?)null }).Status);
                Assert.Equal("posted", (string)Post(owner, count)["status"]);
            }
            else owner.Ok($"stock-counts/{count}/cancel");

            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM stock_counts WHERE status='posted'"));
            Assert.Equal(9, _t.Remaining(free));
            Assert.Equal(10, _t.Remaining(held));
        }

        [Fact] public void A_recount_replaces_the_figure_and_is_audited()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            int count = New(owner);
            Count(owner, count, x, 2);
            Count(owner, count, x, 9);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM stock_count_lines"));
            Assert.Contains("\"counted_qty\":2", _t.Sql(c => Madara.Service.Db.Text(c,
                "SELECT old_json FROM audit_log WHERE action='stock_count_line' ORDER BY id DESC LIMIT 1")));
            Assert.Equal(200, Put(owner, count, new { batch_id = x.Batch, counted_qty = (int?)null }).Status);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_count_lines"));
        }

        [Fact] public void A_batch_held_by_a_slip_is_refused_and_listed_and_the_count_stays_open()
        {
            var held = _t.Stock(qty: 10);
            var free = _t.Stock(qty: 10);
            var owner = Owner();
            var slip = _t.Login("assistant", "S1").Ok("slips", new { lines = new[] { TestService.Line(held, 2) } });
            int count = New(owner);
            Count(owner, count, held, 8);
            Count(owner, count, free, 9);

            var result = Post(owner, count);
            Assert.Equal("open", (string)result["status"]);
            Assert.Equal(held.Batch, (int)result["refused"][0]["batch_id"]);
            Assert.Contains("held", (string)result["refused"][0]["reason"]);
            Assert.Equal(10, _t.Remaining(held));
            Assert.Equal(9, _t.Remaining(free));

            // the slip goes, but the figure was taken while units were held
            owner.Ok($"slips/{slip["id"]}/cancel", new { reason = "customer left" });
            Assert.Contains("count it again", (string)Post(owner, count)["refused"][0]["reason"]);
            Count(owner, count, held, 8);
            Assert.Equal("posted", (string)Post(owner, count)["status"]);
            Assert.Equal(8, _t.Remaining(held));
            Assert.Equal(9, _t.Remaining(free));      // posted once
        }

        [Fact] public void An_adjustment_after_the_count_asks_for_a_recount()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            int count = New(owner);
            Count(owner, count, x, 8);
            owner.Ok("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, qty_change = -2, reason = "damaged" } } });

            var result = Post(owner, count);
            Assert.Contains("adjusted after", (string)result["refused"][0]["reason"]);
            Assert.Equal(8, _t.Remaining(x));
        }

        [Fact] public void Damaged_units_are_not_part_of_the_count()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            owner.Ok("stock-adjustments", new { lines = new[] { new { batch_id = x.Batch, qty_change = -3, reason = "damaged" } } });
            int count = New(owner);
            Count(owner, count, x, 6);
            Post(owner, count);
            Assert.Equal(6, _t.Remaining(x));
            Assert.Equal(3, _t.Count($"SELECT damaged_qty FROM batches WHERE id={x.Batch}"));
        }

        [Fact] public void Expected_quantity_is_shown_only_on_review_to_those_who_post()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            var preparer = _t.Login("preparer", "P1");
            int count = New(preparer);
            Count(preparer, count, x, 8);

            var batches = preparer.Get($"stock-counts/{count}/batches").Body;
            Assert.Null(batches["batches"][0]["expected"]);
            Assert.Null(batches["batches"][0]["remaining_qty"]);
            Assert.Null(preparer.Get($"stock-counts/{count}?review=true").Body["lines"][0]["expected"]);
            Assert.Null(owner.Get($"stock-counts/{count}").Body["lines"][0]["expected"]);
            var review = owner.Get($"stock-counts/{count}?review=true").Body["lines"][0];
            Assert.Equal(10, (int)review["expected"]);
            Assert.Equal(-2, (int)review["difference"]);
        }

        [Fact] public void Who_may_count_and_who_may_post()
        {
            var x = _t.Stock(qty: 10);
            foreach (var user in new[] { "assistant", "cashier" })
            {
                var s = _t.Login(user, "X1");
                Assert.Equal(403, s.Get("stock-counts").Status);
                Assert.Equal(403, s.Post("stock-counts", new { name = "n", scope = "all" }).Status);
            }
            var pharmacist = _t.Login("pharmacist", "P1");
            int count = New(pharmacist);
            Count(pharmacist, count, x, 8);
            Assert.Equal(403, TryPost(pharmacist, count, "x").Status);
            Assert.Equal(403, pharmacist.Post($"stock-counts/{count}/cancel").Status);
            Assert.Equal(401, _t.Anonymous().Get("stock-counts").Status);

            _t.Sql("UPDATE users SET can_manage_stock=1 WHERE username='cashier'");     // chosen staff
            var chosen = _t.Login("cashier", "X1");
            Assert.Equal(200, TryPost(chosen, count, Reviewed(chosen, count)).Status);
            Assert.Equal(8, _t.Remaining(x));
        }

        [Fact] public void A_count_of_one_rack_or_supplier_takes_only_its_batches()
        {
            var a = _t.Stock(qty: 1);
            var b = _t.Stock(qty: 1);
            _t.Sql($"UPDATE items SET rack_location='A-1' WHERE id={a.Item}");
            var owner = Owner();
            int count = New(owner, "rack", "a-1");
            Assert.Equal(1, (int)owner.Get($"stock-counts/{count}/batches").Body["total"]);
            Assert.Equal(400, Put(owner, count, new { batch_id = b.Batch, counted_qty = 1 }).Status);
            Assert.Equal(400, owner.Post("stock-counts", new { name = "n", scope = "rack", rack = "nowhere" }).Status);

            int supplier = (int)_t.Count($"SELECT supplier_id FROM batches WHERE id={a.Batch}");
            Assert.Equal(2, (int)owner.Get($"stock-counts/{New(owner, "supplier", supplier: supplier)}/batches").Body["total"]);
            Assert.Equal(new[] { "A-1" }, owner.Get("stock-counts/options").Body["racks"].Select(r => (string)r).ToArray());
        }

        [Fact] public void Search_finds_by_barcode_name_or_batch_and_shows_empty_batches()
        {
            var x = _t.Stock(qty: 2, barcode: "4790001");
            _t.Stock(qty: 2);
            var owner = Owner();
            _t.Sql($"UPDATE batches SET remaining_qty=0 WHERE id={x.Batch}");
            int count = New(owner);
            int Total(string q) => (int)owner.Get($"stock-counts/{count}/batches?q={q}").Body["total"];
            Assert.Equal(1, Total(""));          // nothing is on the shelf for the first
            Assert.Equal(1, Total("4790001"));
            Assert.Equal(1, Total("B1"));
            Assert.Equal(2, Total("medicine"));
            Assert.Equal(0, Total("%25"));       // a percent sign is only a percent sign
        }

        [Fact] public void Stock_not_in_the_system_is_noted_and_never_posted()
        {
            _t.Stock(qty: 4);
            var owner = Owner();
            int count = New(owner);
            Assert.Equal(400, TryPost(owner, count, Reviewed(owner, count)).Status);      // nothing counted
            Assert.Equal(200, Put(owner, count, new { note = "Zinc syrup batch Z9", counted_qty = 3 }).Status);
            Assert.Equal(400, Put(owner, count, new { note = "", counted_qty = 3 }).Status);
            var result = Post(owner, count);
            Assert.Equal(1, (int)result["noted"]);
            Assert.Equal(0, (int)result["posted"]);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM stock_adjustments"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM batches"));
        }

        [Fact] public void A_cancelled_count_posts_nothing()
        {
            var x = _t.Stock(qty: 10);
            var owner = Owner();
            int count = New(owner);
            Count(owner, count, x, 1);
            Assert.Equal("cancelled", (string)owner.Ok($"stock-counts/{count}/cancel")["status"]);
            Assert.Equal(409, TryPost(owner, count, Reviewed(owner, count)).Status);
            Assert.Equal(10, _t.Remaining(x));
        }

        [Fact] public void Posting_and_a_sale_at_the_same_moment_keep_the_stock_right()
        {
            var owner = Owner();
            var till = _t.Till("C1");
            for (int round = 0; round < 8; round++)
            {
                var x = _t.Stock(qty: 1);
                int count = New(owner);
                Count(owner, count, x, 0);      // the last unit cannot be found
                string revision = Reviewed(owner, count);

                Reply sale = null, post = null;
                var go = new ManualResetEventSlim();
                var seller = new Thread(() => { go.Wait(); sale = Sell(till, x, 1); });
                var poster = new Thread(() => { go.Wait(); post = TryPost(owner, count, revision); });
                seller.Start(); poster.Start(); go.Set();
                seller.Join(); poster.Join();

                Assert.True(post.Status == 200, post.Body.ToString());
                Assert.True(sale.Status == 201 || sale.Status == 409 || sale.Status == 422, sale.Body.ToString());
                Assert.Equal(0, _t.Remaining(x));
                bool sold = sale.Status == 201, adjusted = (int)post.Body["posted"] == 1;
                Assert.True(sold ^ adjusted, $"the one unit went twice or nowhere: sale {sale.Status}, post {post.Body}");
                if (!adjusted) owner.Ok($"stock-counts/{count}/cancel");
            }
        }

        [Fact] public void A_version_10_database_upgrades_and_running_it_again_changes_nothing()
        {
            string Columns() => _t.Sql(c => Madara.Service.Db.Text(c, @"SELECT group_concat(t||'.'||name||':'||type, ';') FROM
                (SELECT 'stock_counts' t, name, type FROM pragma_table_info('stock_counts')
                 UNION ALL SELECT 'stock_count_lines', name, type FROM pragma_table_info('stock_count_lines') ORDER BY 1, 2)"));
            string fresh = Columns();
            Assert.False(string.IsNullOrEmpty(fresh));
            _t.Sql("DROP TABLE stock_count_lines");
            _t.Sql("DROP TABLE stock_counts");
            _t.Sql("DELETE FROM settings WHERE key='phone_access_enabled'");
            _t.Sql("PRAGMA user_version = 10");

            _t.Restart();
            Assert.Equal(fresh, Columns());
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM settings WHERE key='phone_access_enabled' AND value='0'"));

            _t.Sql("UPDATE settings SET value='1' WHERE key='phone_access_enabled'");
            _t.Restart();
            Assert.Equal(fresh, Columns());
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM settings WHERE key='phone_access_enabled' AND value='1'"));
        }
    }
}
