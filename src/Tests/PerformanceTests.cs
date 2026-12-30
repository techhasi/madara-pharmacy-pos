using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Madara.Tests
{
    public sealed class PerformanceTests : IDisposable
    {
        private readonly TestService _t = new TestService();
        private readonly ITestOutputHelper _out;
        public PerformanceTests(ITestOutputHelper output) => _out = output;
        public void Dispose() => _t.Dispose();

        [Fact]
        public void Search_is_under_200ms_with_9000_items()      // US-01 AC1
        {
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<9000)
                     INSERT INTO items(code,name,generic_name,unit_name,pack_size)
                     SELECT printf('P%05d',i), printf('Product %05d tablet',i), printf('generic%d',i%300), 'tablet', 10 FROM n;
                     INSERT INTO item_prices(item_id,cost_cents,selling_price_cents,wholesale_price_cents)
                     SELECT id,100,150,140 FROM items;
                     INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                     SELECT id,'A',date('now','+1 year'),50,50,100 FROM items;
                     INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                     SELECT id,'B',date('now','+2 year'),50,50,100 FROM items;");
            var session = _t.Login("assistant");

            var times = new List<long>();
            foreach (var q in new[] { "P04", "Pro", "p", "gen", "tab", "004", "P00001", "nothing", "899", "t" })
            {
                var watch = Stopwatch.StartNew();
                Assert.Equal(200, session.Get("items/search?limit=50&q=" + q).Status);
                times.Add(watch.ElapsedMilliseconds);
            }
            _out.WriteLine("ms: " + string.Join(", ", times));
            Assert.True(times.Max() < 200, "slowest search took " + times.Max() + " ms: " + string.Join(", ", times));

            // the items list and dashboard count stock states over the whole catalogue
            var owner = _t.Login("owner", "O1");
            long Time(string path)
            {
                var watch = Stopwatch.StartNew();
                Assert.Equal(200, owner.Get(path).Status);
                _out.WriteLine(path + ": " + watch.ElapsedMilliseconds + " ms");
                return watch.ElapsedMilliseconds;
            }
            foreach (var path in new[] { "items", "items?filter=low", "items?filter=out&offset=100", "items?q=tab", "reports/dashboard" })
                Assert.InRange(Time(path), 0, 1000);
        }
    }
}
