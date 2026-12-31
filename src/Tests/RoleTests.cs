using System;
using System.IO;
using System.Linq;
using Madara.Service;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Owner rule of 2026-12-30: one person can hold several roles and may do what any of them may.</summary>
    public sealed class RoleTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        public void Dispose() => _t.Dispose();

        private static Reply Patch(Session by, int id, object change) => by.Send("PATCH", "/api/v1/users/" + id, change);

        private int Id(string username) => (int)_t.Count($"SELECT id FROM users WHERE username='{username}'");

        private string Roles(string username)
            => _t.Sql(c => c.Text($"SELECT group_concat(role) FROM (SELECT role FROM user_roles WHERE user_id={Id(username)} ORDER BY role)"));

        private void Give(string username, params string[] roles)
            => Assert.Equal(200, Patch(_t.Login("owner", "ADMIN"), Id(username), new { roles }).Status);

        [Fact] public void Any_held_role_opens_the_door_and_login_lists_them()
        {
            Assert.Equal(403, _t.Login("cashier").Get("reports/expiring-batches").Status);
            Give("cashier", "preparer", "cashier");

            var body = _t.Anonymous().Ok("auth/login", new { username = "cashier", pin = TestService.Pins["cashier"], station = "T1" });
            Assert.Equal(new[] { "preparer", "cashier" }, body["user"]["roles"].Select(r => (string)r).ToArray());

            var s = _t.Login("cashier");
            Assert.Equal(200, s.Get("slips").Status);                          // cashier
            Assert.Equal(200, s.Get("reports/expiring-batches").Status);       // preparer
            Assert.Equal(200, s.Get("items").Status);                          // preparer
            Assert.Equal(200, s.Get("suppliers").Status);                      // preparer
            Assert.Equal(403, s.Get("users").Status);                          // neither
        }

        [Fact] public void A_cashier_who_is_also_an_assistant_needs_no_setting_for_credit_notes()
        {
            var x = _t.Stock();
            Give("assistant", "assistant", "cashier");
            var note = new { reason = "wrong item", refund_method = "cash", lines = new[] { new { item_id = x.Item, qty = 1, unit_price_cents = 2500, return_stock = false } } };
            Assert.Equal(201, _t.Login("assistant").Post("credit-notes", note).Status);
        }

        [Fact] public void Removing_a_role_ends_the_live_session_and_closes_its_screens()
        {
            Give("cashier", "cashier", "preparer");
            var s = _t.Login("cashier");
            Assert.Equal(200, s.Get("reports/expiring-batches").Status);

            Give("cashier", "cashier");
            Assert.Equal(401, s.Get("reports/expiring-batches").Status);
            var again = _t.Login("cashier");
            Assert.Equal(403, again.Get("reports/expiring-batches").Status);
            Assert.Equal(403, again.Get("items").Status);
            Assert.Equal(200, again.Get("slips").Status);
        }

        [Fact] public void A_lone_role_equal_to_the_main_one_keeps_the_others()
        {
            var o = _t.Login("owner");
            Give("cashier", "cashier", "preparer");         // main role stays cashier
            Assert.Equal(200, Patch(o, Id("cashier"), new { display_name = "Kamal", role = "cashier" }).Status);
            Assert.Equal("cashier,preparer", Roles("cashier"));

            Assert.Equal(200, Patch(o, Id("cashier"), new { role = "pharmacist" }).Status);
            Assert.Equal("pharmacist", Roles("cashier"));
        }

        [Fact] public void Cost_stays_with_the_owner_and_chosen_staff_whatever_else_is_held()
        {
            var x = _t.Stock();
            bool SeesCost(string user) => _t.Login(user).Get($"items/{x.Item}").Body.ToString().Contains("cost_cents");

            Give("cashier", "preparer", "cashier", "pharmacist");
            Assert.False(SeesCost("cashier"));
            Give("cashier", "cashier", "owner");
            Assert.True(SeesCost("cashier"));
            Assert.Equal("owner", _t.Sql(c => c.Text("SELECT role FROM users WHERE username='cashier'")));
        }

        [Fact] public void At_least_one_known_role_is_required()
        {
            var o = _t.Login("owner");
            foreach (var roles in new[] { new string[0], new[] { "cashier", "boss" } })
            {
                Assert.Equal(400, o.Post("users", new { username = "n", pin = "246810", roles }).Status);
                Assert.Equal(400, Patch(o, Id("cashier"), new { roles }).Status);
            }
            Assert.Equal(400, o.Post("users", new { username = "n", pin = "246810" }).Status);
            Assert.Equal("cashier", Roles("cashier"));

            var made = o.Ok("users", new { username = "n", pin = "246810", roles = new[] { "cashier", "preparer", "cashier" } });
            Assert.Equal("preparer", (string)made["role"]);
            Assert.Equal("cashier,preparer", Roles("n"));
        }

        [Theory]
        [InlineData("assistant")] [InlineData("preparer")] [InlineData("cashier")] [InlineData("pharmacist")]
        public void Only_an_owner_can_grant_or_remove_the_owner_role(string role)
        {
            var s = _t.Login(role);
            Assert.Equal(403, Patch(s, s.UserId, new { roles = new[] { role, "owner" } }).Status);
            Assert.Equal(403, Patch(s, Id("owner"), new { roles = new[] { role } }).Status);
            Assert.Equal(403, s.Post("users", new { username = "n", pin = "246810", roles = new[] { "owner" } }).Status);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM user_roles WHERE role='owner'"));
        }

        [Fact] public void The_last_active_owner_keeps_the_owner_role()
        {
            var o = _t.Login("owner");
            var refused = Patch(o, o.UserId, new { roles = new[] { "pharmacist" } });
            Assert.Equal(422, refused.Status);
            Assert.Equal("last_owner", refused.Code);
            Assert.Equal("owner", Roles("owner"));

            Assert.Equal(200, Patch(o, o.UserId, new { roles = new[] { "pharmacist", "owner" } }).Status);
            Assert.Equal("owner,pharmacist", Roles("owner"));
        }

        [Fact] public void Owner_key_wraps_follow_the_role_set_and_changes_are_audited()
        {
            int Wraps() => new OwnerKeys(_t.DataDir).Load().Count;
            var o = _t.Login("owner");
            var before = _t.Login("pharmacist", "P1");

            Assert.Equal(200, Patch(o, before.UserId, new { roles = new[] { "pharmacist", "owner" } }).Status);
            Assert.Equal(401, before.Get("slips").Status);                      // signs in again for the new screens
            Assert.Equal(1, Wraps());                                           // made at the next sign-in
            _t.Login("pharmacist");
            Assert.Equal(2, Wraps());
            Assert.Equal(200, Patch(o, before.UserId, new { roles = new[] { "pharmacist" } }).Status);
            Assert.Equal(1, Wraps());

            Assert.Equal(2, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='user_patch' AND old_json LIKE '%pharmacist%' AND new_json LIKE '%owner%' OR " +
                                     "action='user_patch' AND old_json LIKE '%owner%' AND new_json LIKE '%pharmacist%'"));
        }

        [Fact] public void Upgrade_gives_every_user_their_present_role_and_can_run_twice()
        {
            _t.Sql("DROP TRIGGER trg_users_main_role");
            _t.Sql("DROP TABLE user_roles");
            _t.Sql("PRAGMA user_version = 6");
            _t.Restart();
            Assert.Equal(TestService.LatestSchema, _t.Count("PRAGMA user_version"));      // v7 then v8 run
            Assert.Equal(5, _t.Count("SELECT COUNT(*) FROM user_roles r JOIN users u ON u.id=r.user_id AND u.role=r.role"));
            Assert.Equal(5, _t.Count("SELECT COUNT(*) FROM user_roles"));

            Give("cashier", "cashier", "preparer");
            _t.Sql("PRAGMA user_version = 6");      // running it again does no harm
            _t.Restart();
            Assert.Equal("cashier,preparer", Roles("cashier"));
            Assert.Equal(6, _t.Count("SELECT COUNT(*) FROM user_roles"));
        }
    }
}
