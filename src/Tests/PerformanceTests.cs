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
        public void Sales_report_is_under_1s_with_20000_bills()
        {
            _t.Sql(@"INSERT INTO items(code,name,unit_name,pack_size)
                     WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<500)
                     SELECT printf('P%05d',i), printf('Product %05d',i), 'tablet', 10 FROM n;
                     INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                     SELECT id,'A',date('now','+1 year'),50,50,100 FROM items;
                     INSERT INTO slips(slip_no,status,created_by,expires_at) VALUES('S','paid',1,datetime('now'));
                     WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<20000)
                     INSERT INTO bills(bill_no,slip_id,type,cashier_id,gross_cents,net_cents,paid_cents,paid_at)
                     SELECT 'B'||i, 1, 'normal', 1+i%5, 1000, 900, 900, datetime('now','-'||(i%400)||' days') FROM n;
                     INSERT INTO bill_payments(bill_id,method,amount_cents) SELECT id, CASE id%3 WHEN 0 THEN 'card' ELSE 'cash' END, 900 FROM bills;
                     INSERT INTO bill_lines(bill_id,item_id,batch_id,qty,unit_price_cents,line_total_cents)
                     SELECT b.id, x.id, x.id, 1, 500, 500 FROM bills b JOIN batches x ON x.id IN (1+b.id%500, 1+(b.id+7)%500);");
            var owner = _t.Login("owner", "O1");
            var from = TestService.Date(-399);
            foreach (var path in new[] { "reports/sales?from=" + from + "&to=" + TestService.Date(0) + "&group=month",
                                         "reports/sales?from=" + from + "&to=" + TestService.Date(0) + "&method=card&user_id=2",
                                         "reports/sales", "reports/stock" })
            {
                var watch = Stopwatch.StartNew();
                Assert.Equal(200, owner.Get(path).Status);
                _out.WriteLine(path + ": " + watch.ElapsedMilliseconds + " ms");
                Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
            }
        }

        [Fact]
        public void Medicine_report_is_under_1s_with_9000_items_and_20000_bills()
        {
            _t.Sql(@"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<9000)
                     INSERT INTO items(code,name,generic_name,manufacturer,unit_name,pack_size)
                     SELECT printf('P%05d',i), printf('Product %05d',i), printf('generic%d',i%300), printf('maker%d',i%20), 'tablet', 10 FROM n;
                     INSERT INTO batches(item_id,batch_no,expiry_date,received_qty,remaining_qty,cost_cents)
                     SELECT id,'A',date('now','+1 year'),50,50,100 FROM items;
                     INSERT INTO slips(slip_no,status,created_by,expires_at) VALUES('S','paid',1,datetime('now'));
                     WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<20000)
                     INSERT INTO bills(bill_no,slip_id,type,cashier_id,gross_cents,net_cents,paid_cents,paid_at)
                     SELECT 'B'||i, 1, 'normal', 1+i%5, 1000, 1000, 1000, datetime('now','-'||(i%400)||' days') FROM n;
                     INSERT INTO bill_payments(bill_id,method,amount_cents) SELECT id, CASE id%3 WHEN 0 THEN 'card' ELSE 'cash' END, 1000 FROM bills;
                     INSERT INTO bill_lines(bill_id,item_id,batch_id,qty,unit_price_cents,line_total_cents)
                     SELECT b.id, x.id, x.id, 1, 500, 500 FROM bills b JOIN batches x ON x.id IN (1+b.id%9000, 1+(b.id+7)%9000);");
            var owner = _t.Login("owner", "O1");
            string all = "reports/medicines?from=" + TestService.Date(-399) + "&to=" + TestService.Date(0);
            foreach (var path in new[] { all, all + "&group=month&method=card&user_id=2", all + "&moving=not_selling&sort=name",
                                         all + "&q=Product&manufacturer=maker3", all + "&format=pivot&group=month",
                                         "reports/medicines", "reports/medicines/filters", all + "&sort=profit&sale_type=retail",
                                         "reports/sales?from=" + TestService.Date(-399) + "&to=" + TestService.Date(0) + "&group=month", "reports/sales" })
            {
                var watch = Stopwatch.StartNew();
                Assert.Equal(200, owner.Get(path).Status);
                _out.WriteLine(path + ": " + watch.ElapsedMilliseconds + " ms");
                Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
            }
        }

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
