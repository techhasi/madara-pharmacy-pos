using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Hunt 3 (API, backend and security): docs/qa/defects.md, QS-n.</summary>
    public sealed class QaHunt3Security : IDisposable
    {
        private readonly TestService _t = new TestService();
        private static readonly HttpClient Http = new HttpClient();
        public void Dispose() => _t.Dispose();

        private int Chunked(string json)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, _t.Url + "/api/v1/auth/login")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            req.Headers.TransferEncodingChunked = true;
            return (int)Http.SendAsync(req).GetAwaiter().GetResult().StatusCode;
        }

        [Fact]
        public void QS1_a_chunked_body_is_held_to_the_same_size_limit()
        {
            string Login(int padding) => "{\"username\":\"cashier\",\"pin\":\"4444\",\"station\":\"T1\",\"x\":\"" + new string('a', padding) + "\"}";
            Assert.Equal(200, Chunked(Login(10)));
            Assert.Equal(413, Chunked(Login(1024 * 1024)));
        }

        [Fact]
        public void QS2_wrong_pins_sent_together_still_lock_after_five()
        {
            var replies = Enumerable.Range(0, 15)
                .Select(n => Task.Factory.StartNew(
                    () => _t.Anonymous("T" + n).Post("auth/login", new { username = "cashier", pin = "0000", station = "T" + n }),
                    TaskCreationOptions.LongRunning))
                .ToArray().Select(t => t.Result).ToList();

            Assert.Equal(5, replies.Count(r => r.Status == 401));
            Assert.Equal(10, replies.Count(r => r.Status == 403 && r.Code == "locked"));
            Assert.Equal(5, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_login_fail'"));
        }

        [Fact]
        public void QS3_a_very_long_station_name_is_not_written_to_the_audit_log()
        {
            string station = new string('S', 5000);
            Assert.Equal(400, _t.Anonymous().Post("auth/login", new { username = "nobody", pin = "0000", station }).Status);
            Assert.Equal(401, _t.Anonymous(station).Get("users").Status);
            Assert.True(_t.Count("SELECT COALESCE(MAX(LENGTH(ip_or_station)),0) FROM audit_log") <= 64);
        }

        [Theory]
        [InlineData("phone_access_enabled", "1\n")]
        [InlineData("assistant_can_create_credit_notes", "1\n")]
        [InlineData("max_discount_pct_bps", "\u0665\u0660\u0660")]
        [InlineData("slip_expiry_minutes", "3\u0660")]
        public void QS4_a_setting_the_service_could_not_read_is_refused(string key, string value)
        {
            var owner = _t.Login("owner");
            Assert.Equal(400, owner.Send("PUT", "/api/v1/settings/" + key, new { value }).Status);
        }

        [Fact]
        public void QS8_the_statement_answer_has_only_the_documented_field_names()
        {
            var stock = _t.Stock();
            var owner = _t.Login("owner");
            var grn = owner.Post("grns", new
            {
                supplier_id = 1, invoice_no = "QS8", invoice_date = TestService.Date(0),
                invoice_gross_cents = 100, invoice_discount_cents = 0, invoice_total_cents = 100,
                lines = new[] { new { item_id = stock.Item, batch_no = "QS8", expiry_date = TestService.Date(300), received_qty = 1,
                    unit_cost_cents = 100, selling_price_cents = 200, wholesale_price_cents = 200 } }
            });
            Assert.Equal(201, grn.Status);
            Assert.Equal(200, owner.Post($"grns/{grn.Body["id"]}/confirm", new { }).Status);

            var r = owner.Get("suppliers/1/statement");
            Assert.Equal(200, r.Status);
            var names = r.Body["invoices"].SelectMany(i => ((Newtonsoft.Json.Linq.JObject)i).Properties().Select(p => p.Name)).ToList();
            Assert.Contains("grn_id", names);
            Assert.DoesNotContain(names, n => n.Any(char.IsUpper));
        }

        private (int Status, string Body, long Ms) SignIn(string username, string pin, string station)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var r = _t.Anonymous(station).Post("auth/login", new { username, pin, station });
            return (r.Status, r.Body?.ToString(), timer.ElapsedMilliseconds);
        }

        [Fact]
        public void QS6_an_unknown_name_is_answered_as_a_wrong_pin_is()
        {
            SignIn("owner", "1111", "T0");      // warm up
            var known = Enumerable.Range(0, 7).Select(_ => SignIn("cashier", "0000", "T1")).ToList();
            var unknown = Enumerable.Range(0, 7).Select(_ => SignIn("nobody", "0000", "T2")).ToList();

            // five refusals, then locked: the same words for both
            Assert.Equal(known.Select(r => (r.Status, r.Body)), unknown.Select(r => (r.Status, r.Body)));
            Assert.Equal(403, unknown[6].Status);
        }

        [Fact]
        public void QS6_a_name_that_does_not_exist_is_not_answered_sooner()
        {
            SignIn("owner", "1111", "T0");      // warm up
            var known = new System.Collections.Generic.List<long>();
            var unknown = new System.Collections.Generic.List<long>();
            // one wrong PIN for each name, so none is locked, and the two kinds taken in turn so load falls on both
            var names = new[] { "owner", "assistant", "preparer", "cashier", "pharmacist" };
            for (int n = 0; n < names.Length; n++)
            {
                var a = SignIn(names[n], "0000", "T1");
                var b = SignIn("nobody" + n, "0000", "T2");
                Assert.Equal((401, 401), (a.Status, b.Status));
                known.Add(a.Ms);
                unknown.Add(b.Ms);
            }

            // a PIN check takes nearly all the time; without one the answer is many times quicker
            long Median(System.Collections.Generic.List<long> x) => x.OrderBy(m => m).ElementAt(x.Count / 2);
            Assert.InRange(Median(unknown), Median(known) / 4, Median(known) * 4 + 100);
        }

        [Fact]
        public void QS1_a_body_with_a_declared_length_is_held_to_the_limit()
        {
            int Sized(int padding)
            {
                string json = "{\"username\":\"cashier\",\"pin\":\"4444\",\"station\":\"T1\",\"x\":\"" + new string('a', padding) + "\"}";
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                Assert.NotNull(content.Headers.ContentLength);
                return (int)Http.PostAsync(_t.Url + "/api/v1/auth/login", content).GetAwaiter().GetResult().StatusCode;
            }
            Assert.Equal(200, Sized(10));
            Assert.Equal(413, Sized(1024 * 1024));
        }

        [Fact]
        public void QS6_an_inactive_name_is_said_to_be_so_only_to_someone_with_its_pin()
        {
            _t.Sql("UPDATE users SET active=0 WHERE username='cashier'");
            var wrong = SignIn("cashier", "0000", "T1");
            var nobody = SignIn("nobody", "0000", "T2");
            Assert.Equal((nobody.Status, nobody.Body), (wrong.Status, wrong.Body));
            Assert.Equal(403, SignIn("cashier", "4444", "T1").Status);
        }

        [Fact]
        public void QS7_a_flood_of_refused_requests_adds_few_audit_rows_and_says_how_many()
        {
            for (int n = 0; n < 150; n++)
                Assert.Equal(401, _t.Anonymous("made-up-" + n).Get("users").Status);

            // 10 one by one; twice that if the minute turned meanwhile. The rest are added up by address
            Flush();
            long written = _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_denied'");
            Assert.InRange(written, 10, 20);
            Assert.Equal(150, written + _t.Count("SELECT SUM(json_extract(new_json,'$.suppressed')) FROM audit_log WHERE action='auth_suppressed'"));
            // the station is only what the sender claims, so the address is kept beside it
            Assert.Equal(written, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_denied' AND ip_or_station LIKE 'made-up-%' AND json_extract(new_json,'$.from') IN ('127.0.0.1','::1')"));

            // the flood does not stop a real person's wrong PINs from being counted towards the lock
            for (int n = 0; n < 5; n++) Assert.Equal(401, SignIn("cashier", "0000", "T1").Status);
            Assert.Equal(403, SignIn("cashier", "4444", "T1").Status);
        }

        [Fact]
        public void QS7_refused_sign_ins_are_limited_too()
        {
            for (int n = 0; n < 18; n++) SignIn("nobody", "0000", "made-up-" + n);
            Assert.InRange(_t.Count("SELECT COUNT(*) FROM audit_log WHERE action IN ('auth_login_fail','auth_login_refused')"), 10, 18 - 1);
        }

        private static void Flush()
        {
            using (var conn = Madara.Service.Db.Open()) Madara.Service.RefusalLog.Flush(conn, now: true);
        }

        [Fact]
        public void QS7_one_noisy_address_does_not_hide_another()
        {
            for (int n = 0; n < 500; n++) Madara.Service.RefusalLog.Next("10.0.0.1");
            Assert.Equal(10, Enumerable.Range(0, 10).Count(_ => Madara.Service.RefusalLog.Next("10.0.0.2")));
            Flush();
            Assert.True(_t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_suppressed' AND ip_or_station='10.0.0.1' AND new_json LIKE '%refused requests from IP 10.0.0.1 suppressed%'") > 0);
            Assert.Equal(0, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_suppressed' AND ip_or_station='10.0.0.2'"));
        }

        [Fact]
        public void QS7_what_a_signed_in_user_was_refused_is_always_written()
        {
            var cashier = _t.Login("cashier");
            for (int n = 0; n < 150; n++) Assert.Equal(401, _t.Anonymous("x").Get("users").Status);
            for (int n = 0; n < 30; n++) Assert.Equal(403, cashier.Get("users").Status);
            Assert.Equal(30, _t.Count($"SELECT COUNT(*) FROM audit_log WHERE action='auth_denied' AND user_id={cashier.UserId}"));
        }

        [Fact]
        public void QS9_the_main_PC_can_end_a_lock_and_the_count_starts_again()
        {
            for (int n = 0; n < 5; n++) Assert.Equal(401, SignIn("owner", "0000", "T1").Status);
            Assert.Equal(403, SignIn("owner", "1111", "T1").Status);

            Assert.Equal(1, Command("--unlock", "nobody"));
            Assert.True(Command("--unlock", "owner") == 0, _said);

            // one more wrong PIN does not lock it again at once
            Assert.Equal(401, SignIn("owner", "0000", "T1").Status);
            Assert.Equal(200, SignIn("owner", "1111", "T1").Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='auth_unlock' AND user_id=(SELECT id FROM users WHERE username='owner')"));
        }

        private string _said;

        /// <summary>The service's own command, on this test's data folder.</summary>
        private int Command(params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo(
            // the service as it is built and shipped: the copy among the tests has their versions of the libraries
            System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory.Replace(@"\Tests\bin\", @"\Service\bin\"), "MadaraService.exe"), string.Join(" ", args))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.EnvironmentVariables["MADARA_DATA"] = _t.DataDir;
            using (var run = System.Diagnostics.Process.Start(start))
            {
                var errors = run.StandardError.ReadToEndAsync();
                run.StandardOutput.ReadToEnd();
                Assert.True(run.WaitForExit(60000));
                _said = errors.Result;
                return run.ExitCode;
            }
        }

        [Fact]
        public void QS7_a_PIN_given_to_approve_a_discount_counts_against_the_address()
        {
            var stock = _t.Stock();
            var cashier = _t.Till("cashier");
            var slip = cashier.Post("slips", new { lines = new[] { new { item_id = stock.Item, batch_id = stock.Batch, qty = 1, unit_price_cents = 2500 } } });
            Assert.Equal(201, slip.Status);
            int Approve(int n) => cashier.Post("bills", new
            {
                slip_id = (int)slip.Body["id"], discount_type = "percent", discount_value = 5000, discount_reason = "r",
                override_username = "nobody" + n, override_pin = "0000", payments = new[] { new { method = "cash", amount_cents = 2500 } }
            }).Status;
            var replies = Enumerable.Range(0, 21).Select(Approve).ToList();
            Assert.All(replies.Take(20), s => Assert.Equal(401, s));
            Assert.Equal(429, replies[20]);
        }

        [Fact]
        public void OQ324_the_third_and_fourth_wrong_PINs_warn_and_the_fifth_locks_for_any_name()
        {
            System.Collections.Generic.List<(int, string, string)> Five(string name, string station) => Enumerable.Range(0, 6).Select(_ =>
            {
                var r = _t.Anonymous(station).Post("auth/login", new { username = name, pin = "0000", station });
                return (r.Status, r.Code, (string)r.Body["error"]);
            }).ToList();
            var known = Five("cashier", "T1");

            const string Left = "Wrong username or PIN. {0} left before sign-in is locked for 15 minutes.";
            Assert.Equal((401, "bad_credentials", "bad credentials"), known[0]);
            Assert.Equal((401, "bad_credentials", "bad credentials"), known[1]);
            Assert.Equal((401, "bad_credentials", string.Format(Left, "2 tries")), known[2]);
            Assert.Equal((401, "bad_credentials", string.Format(Left, "1 try")), known[3]);
            Assert.Equal((401, "locked", "Wrong username or PIN. Sign-in is locked for 15 minutes."), known[4]);
            Assert.Equal((403, "locked"), (known[5].Item1, known[5].Item2));
            Assert.Equal(known, Five("nobody", "T2"));
        }

        // ── guards for what was checked and found right ──

        [Fact]
        public void Every_route_but_health_sign_in_and_the_phone_files_needs_a_token()
        {
            var forged = _t.Anonymous();
            forged.Token = Convert.ToBase64String(new byte[32]);
            foreach (var path in new[] { "items/1", "bills/1", "customers/1", "prescriptions/1", "users", "settings", "slips/1",
                                         "attendance", "shifts/current", "backup/status", "reports/dashboard", "messages" })
            {
                Assert.Equal(401, _t.Anonymous().Get(path).Status);
                Assert.Equal(401, forged.Get(path).Status);
            }
        }

        [Fact]
        public void A_token_stops_working_at_sign_out_and_when_the_owner_changes_the_pin()
        {
            var cashier = _t.Login("cashier");
            Assert.Equal(204, cashier.Post("auth/logout").Status);
            Assert.Equal(401, cashier.Get("shifts/current").Status);

            cashier = _t.Login("cashier");
            var owner = _t.Login("owner", "O1");
            Assert.Equal(200, owner.Send("PATCH", $"/api/v1/users/{cashier.UserId}", new { pin = "9876" }).Status);
            Assert.Equal(401, cashier.Get("shifts/current").Status);
        }
    }
}
