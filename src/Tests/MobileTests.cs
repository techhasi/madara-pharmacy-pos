using System;
using System.Linq;
using System.Net.Http;
using Xunit;

namespace Madara.Tests
{
    /// <summary>US-34: the phone pages served at /m/ and what a phone station may do.</summary>
    public sealed class MobileTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        private static readonly HttpClient Http = new HttpClient();
        public void Dispose() => _t.Dispose();

        private const string Phone = "phone-abc123";

        private void TurnOn(string value = "1")
        {
            var r = _t.Login("owner", "O1").Send("PUT", "/api/v1/settings/phone_access_enabled", new { value });
            Assert.True(r.Status == 200, r.Body?.ToString());
        }

        private HttpResponseMessage Page(string path) => Http.GetAsync(_t.Url + path).GetAwaiter().GetResult();
        private static string Text(HttpResponseMessage r) => r.Content.ReadAsStringAsync().GetAwaiter().GetResult();

        [Theory]
        [InlineData("/m")]
        [InlineData("/m/")]
        [InlineData("/m/index.html")]
        [InlineData("/m/app.js")]
        [InlineData("/m/app.css")]
        public void The_pages_are_off_until_the_owner_turns_them_on(string path)
        {
            Assert.Equal(404, (int)Page(path).StatusCode);
            TurnOn();
            var page = Page(path);
            Assert.Equal(200, (int)page.StatusCode);
            string policy = page.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("default-src 'none'", policy);
            Assert.Contains("script-src 'self';", policy);
            Assert.DoesNotContain("unsafe", policy);
            Assert.Equal("nosniff", page.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.True(page.Headers.CacheControl.NoStore);
            TurnOn("0");
            Assert.Equal(404, (int)Page(path).StatusCode);
        }

        [Fact] public void Only_the_three_files_are_served()
        {
            TurnOn();
            foreach (var path in new[] { "/m/schema.sql", "/m/data.key", "/m/..%2Fmadara.db", "/m/mobile.app.js", "/m/a/b" })
                Assert.Equal(404, (int)Page(path).StatusCode);
        }

        [Fact] public void Only_the_owner_changes_the_setting_and_only_to_0_or_1()
        {
            Assert.Equal(403, _t.Login("pharmacist").Send("PUT", "/api/v1/settings/phone_access_enabled", new { value = "1" }).Status);
            Assert.Equal(400, _t.Login("owner").Send("PUT", "/api/v1/settings/phone_access_enabled", new { value = "yes" }).Status);
            Assert.Equal(404, (int)Page("/m/").StatusCode);
        }

        [Fact] public void A_phone_signs_in_only_while_the_pages_are_on_and_is_cut_off_when_they_are_turned_off()
        {
            var body = new { username = "owner", pin = TestService.Pins["owner"], station = Phone };
            Assert.Equal(403, _t.Anonymous(Phone).Post("auth/login", body).Status);
            TurnOn();
            var phone = _t.Login("owner", Phone);
            Assert.Equal(200, phone.Get("reports/dashboard").Status);
            TurnOn("0");
            Assert.Equal(403, phone.Get("reports/dashboard").Status);
            Assert.Equal(200, _t.Login("owner", "T1").Get("reports/dashboard").Status);      // counters are untouched
        }

        [Fact] public void A_phone_has_the_same_role_checks_as_a_counter()
        {
            _t.Stock();
            TurnOn();
            var cashier = _t.Login("cashier", Phone);
            Assert.Equal(403, cashier.Get("stock-counts").Status);
            Assert.Equal(403, cashier.Get("reports/dashboard").Status);
            var preparer = _t.Login("preparer", Phone);
            Assert.Equal(200, preparer.Get("stock-counts").Status);
            Assert.Equal(403, preparer.Get("reports/dashboard").Status);
        }

        [Fact] public void Five_wrong_PINs_lock_the_user()
        {
            TurnOn();
            var phone = _t.Anonymous(Phone);
            for (int i = 0; i < 5; i++)
                Assert.Equal(401, phone.Post("auth/login", new { username = "preparer", pin = "0000", station = Phone }).Status);
            var locked = phone.Post("auth/login", new { username = "preparer", pin = TestService.Pins["preparer"], station = Phone });
            Assert.Equal(403, locked.Status);
            Assert.Equal("locked", locked.Code);
        }

        [Fact] public void A_device_that_keeps_guessing_is_refused_whoever_it_names()
        {
            TurnOn();
            var phone = _t.Anonymous(Phone);
            // good sign-ins do not count
            for (int i = 0; i < 25; i++) _t.Login("owner", Phone);
            for (int i = 0; i < 20; i++)
                Assert.Equal(401, phone.Post("auth/login", new { username = "nobody" + i, pin = "0000", station = Phone }).Status);
            var refused = phone.Post("auth/login", new { username = "owner", pin = TestService.Pins["owner"], station = Phone });
            Assert.Equal(429, refused.Status);
            Assert.Equal("too_many_attempts", refused.Code);
        }

        [Fact] public void A_token_is_taken_from_the_header_only()
        {
            TurnOn();
            var phone = _t.Login("owner", Phone);
            var other = _t.Anonymous(Phone);
            Assert.Equal(401, other.Get("stock-counts?token=" + Uri.EscapeDataString(phone.Token)).Status);
            // a cross-site page can send neither the header nor a cookie that counts
            var request = new HttpRequestMessage(HttpMethod.Get, _t.Url + "/api/v1/stock-counts");
            request.Headers.Add("Cookie", "token=" + phone.Token);
            request.Headers.Add("X-Station", Phone);
            Assert.Equal(401, (int)Http.SendAsync(request).GetAwaiter().GetResult().StatusCode);
        }

        [Fact] public void The_script_never_writes_markup_and_the_pages_load_nothing_from_outside()
        {
            TurnOn();
            string script = Text(Page("/m/app.js")), html = Text(Page("/m/")), css = Text(Page("/m/app.css"));
            foreach (var sink in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "Function(", "?token", "&token" })
                Assert.DoesNotContain(sink, script);
            foreach (var file in new[] { script, html, css })
                Assert.DoesNotContain("//", file.Replace("// ", ""));      // no http:// or //host address
            Assert.DoesNotContain("style=", html);
            Assert.DoesNotContain("onclick=", html);
        }

        [Fact] public void Names_reach_the_phone_as_data_and_the_page_holds_none_of_them()
        {
            var x = _t.Stock(qty: 3);
            const string nasty = "<img src=x onerror=alert(1)>";
            _t.Sql($"UPDATE items SET name='{nasty}' WHERE id={x.Item}");
            TurnOn();
            var owner = _t.Login("owner", Phone);
            int count = (int)owner.Ok("stock-counts", new { name = nasty, scope = "all" })["id"];
            Assert.Equal(nasty, (string)owner.Get($"stock-counts/{count}/batches").Body["batches"][0]["name"]);
            Assert.DoesNotContain("onerror", Text(Page("/m/")));
            var json = Http.SendAsync(new HttpRequestMessage(HttpMethod.Get, _t.Url + "/api/v1/healthz")).GetAwaiter().GetResult();
            Assert.Equal("application/json", json.Content.Headers.ContentType.MediaType);
        }
    }
}
