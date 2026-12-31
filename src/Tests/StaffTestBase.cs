using System;
using System.IO;
using System.Linq;
using System.Text;
using Madara.Service.Messaging;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Madara.Tests
{
    /// <summary>Arranging sales and reading the raw database for the WP-E tests.</summary>
    public abstract class StaffTestBase : IDisposable
    {
        protected readonly TestService T = new TestService();

        public virtual void Dispose()
        {
            Outbox.Provider = null;
            T.Dispose();
        }

        protected JObject Sell(Session till, (int Item, int Batch) x, int qty = 1, long price = 2500, string method = "cash")
        {
            var slip = T.Login("assistant", "SLIPS").Ok("slips", new { lines = new[] { TestService.Line(x, qty, price) } });
            return till.Ok("bills", new { slip_id = (int)slip["id"], payments = new[] { new { method, amount_cents = qty * price, card_company = method == "card" ? "Visa" : null } } });
        }

        protected JObject Return(Session till, JObject bill, (int Item, int Batch) x, long price = 2500)
            => till.Ok("credit-notes", new
            {
                original_bill_id = (int)bill["id"], reason = "back",
                lines = new[] { new { item_id = x.Item, batch_id = x.Batch, qty = 1, unit_price_cents = price, return_stock = true } }
            });

        protected static Reply Put(Session s, string path, object body) => s.Send("PUT", "/api/v1/" + path, body);

        /// <summary>True when the text is readable anywhere in the database files.</summary>
        protected bool InDatabaseFiles(string text)
            => new[] { "madara.db", "madara.db-wal" }.Select(n => Path.Combine(T.DataDir, n)).Where(File.Exists).Any(path =>
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var copy = new MemoryStream())
                {
                    file.CopyTo(copy);
                    return Encoding.UTF8.GetString(copy.ToArray()).Contains(text);
                }
            });

        protected bool InAudit(string text)
            => T.Count($"SELECT COUNT(*) FROM audit_log WHERE COALESCE(old_json,'') || COALESCE(new_json,'') LIKE '%{text}%'") > 0;
    }
}
