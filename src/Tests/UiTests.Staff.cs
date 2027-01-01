using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Service;
using Madara.Service.Messaging;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        private static void Pick(ListView list, Func<ListViewItem, bool> which)
        {
            list.SelectedItems.Clear();
            list.Items.Cast<ListViewItem>().First(which).Selected = true;
        }

        private async Task SellOne(string user = "cashier", int qty = 2)
        {
            var x = _t.Stock(qty: 10);
            var slip = _t.Login("assistant", "SLIPS").Ok("slips", new { lines = new[] { TestService.Line(x, qty) } });
            _t.Till("C1", user).Ok("bills", new { slip_id = (int)slip["id"], payments = TestService.Cash(qty * 2500) });
            await Task.CompletedTask;
        }

        [Fact]
        public void Delete_claim_button_is_the_owners_and_needs_a_reason() => Sta(async () =>
        {
            ClaimPrint.Print = (title, claim) => true;
            await SellOne();
            var view = new ClaimView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            view.BillNo.Text = (string)_t.Sql(c => c.Text("SELECT bill_no FROM bills"));
            await view.FindBill();
            view.Patient.Text = "Nimal Fernando";
            view.Age.Text = "62";
            view.Doctor.Text = "Dr Silva";
            await view.MakeClaim();
            view.Claims.Items[0].Selected = true;
            Shot(f, "claim-3-delete");

            _answers.Enqueue(new Dictionary<string, string> { { "reason", " " } });
            await view.Delete();
            Assert.StartsWith("Type why", _errors.Last());
            Assert.Single(view.Claims.Items);

            _answers.Enqueue(new Dictionary<string, string> { { "reason", "made twice" } });
            await view.Delete();
            Assert.Empty(view.Claims.Items);
            Assert.Equal(1, _t.Count("SELECT COUNT(*) FROM audit_log WHERE action='claim_delete'"));
        });

        [Fact]
        public void Claim_bill_is_made_printed_and_reprinted_as_a_copy() => Sta(async () =>
        {
            var claims = new List<ClaimDto>();
            bool printed = true;
            ClaimPrint.Print = (title, claim) => { if (printed) claims.Add(claim); return printed; };
            await SellOne();
            var view = new ClaimView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            Assert.Equal("No claim bills made yet.", view.ClaimsNote.Text);
            Shot(f, "claim-1-empty");

            await view.MakeClaim();
            Assert.Equal("Find the bill first.", _errors.Last());

            view.BillNo.Text = (string)_t.Sql(c => c.Text("SELECT bill_no FROM bills"));
            await view.FindBill();
            Assert.Equal(1, view.Lines.Items.Count);
            await view.MakeClaim();
            Assert.Equal("Enter the patient's name.", _errors.Last());
            view.Patient.Text = "Nimal Fernando";
            view.Age.Text = "200";
            await view.MakeClaim();
            Assert.StartsWith("Enter the patient's age", _errors.Last());
            view.Age.Text = "62";
            await view.MakeClaim();
            Assert.Equal("Enter the doctor's name.", _errors.Last());
            view.Doctor.Text = "Dr Perera";
            Shot(f, "claim-2-filled");
            printed = false;                                  // the print dialog was cancelled
            await view.MakeClaim();
            Assert.Empty(claims);
            Assert.Equal(0, _t.Count("SELECT print_count FROM insurance_claims"));
            printed = true;
            Pick(view.Claims, _ => true);
            await view.Reprint();
            Assert.False(claims.Single().Copy);
            Assert.Equal("", view.Patient.Text);
            Assert.Equal(1, view.Claims.Items.Count);

            Pick(view.Claims, _ => true);
            await view.Reprint();
            Assert.True(claims.Last().Copy);
            Assert.Equal("2", view.Claims.Items[0].SubItems[6].Text);
            Shot(f, "claim-3-saved");
            Page(claims.Last(), "claim-4-page", 1);
            Assert.Equal(62, claims.Last().PatientAge);
            Assert.Equal(4, _errors.Count);
        });

        [Fact]
        public void A_long_claim_runs_onto_a_second_page() => Sta(() =>
        {
            var claim = new ClaimDto
            {
                ClaimNo = "CL000009", BillNo = "B000009", PatientName = "P", PatientAge = 40, Doctor = "Dr P",
                CreatedAt = "2027-01-01T00:00:00Z", BillDate = "2027-01-01T00:00:00Z",
                Lines = Enumerable.Range(1, 60).Select(i => new BillLineDto { Name = "Medicine " + i, Qty = 1, UnitPriceCents = 100, LineTotalCents = 100 }).ToList()
            };
            Page(claim, "claim-5-long", 3);
            return Task.CompletedTask;
        });

        /// <summary>Draws the claim as it prints and checks how many A4 pages it takes.</summary>
        private static void Page(ClaimDto claim, string name, int pages)
        {
            int next = 0, page = 0;
            bool more;
            do
            {
                using (var bmp = new Bitmap(ClaimPrint.PageWidth, ClaimPrint.PageHeight))
                {
                    bmp.SetResolution(100, 100);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.PageUnit = GraphicsUnit.Pixel;
                        g.Clear(Color.White);
                        more = ClaimPrint.DrawPage(g, claim, ref next, ++page);
                    }
                    if (!string.IsNullOrEmpty(Shots)) bmp.Save(Path.Combine(Shots, $"{name}-{page}.png"), ImageFormat.Png);
                }
                Assert.True(page < 10);
            } while (more);
            Assert.Equal(pages, page);
            Assert.Equal(claim.Lines.Count, next);
        }

        [Fact]
        public void Messages_screen_queues_cancels_and_shows_the_closing_summary() => Sta(async () =>
        {
            await SellOne();
            var view = new MessagesView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            Assert.StartsWith("Provider not set", view.Provider.Text);
            Assert.Equal("No messages yet.", view.Summary.Text);
            Shot(f, "messages-1-empty");

            Answer(("phone", "0771234567"), ("body", "Your order is ready"));
            await view.New();
            Assert.Equal("queued", view.List.Items[0].SubItems[4].Text);
            Pick(view.List, _ => true);
            await view.Cancel();
            Assert.Equal("cancelled", view.List.Items[0].SubItems[4].Text);

            await view.ShowClosing();
            Assert.Contains("Sales Rs 50.00 (1 bill)", view.ClosingText.Text);
            await view.PrintClosing();
            Assert.Contains(_printed.Last().Doc, l => l.Left == "Sales Rs 50.00 (1 bill)");
            var owner = _t.Login("owner", "S9");
            owner.Send("PUT", "/api/v1/settings/owner_phone", new { value = "0770001111" });
            await view.SendClosing();
            Assert.Equal(2, view.List.Items.Count);

            var fake = new FakeProvider { Fail = true };
            Outbox.Provider = fake;
            try
            {
                var now = DateTime.UtcNow.AddSeconds(1);
                for (int i = 0; i < 3; i++) Outbox.ProcessDue(now.AddHours(i));
                await view.LoadData();
                Assert.Equal("Sending through Test provider", view.Provider.Text);
                Pick(view.List, r => r.SubItems[4].Text == "failed");
                Shot(f, "messages-2-failed");
                await view.Retry();
                Assert.Contains(view.List.Items.Cast<ListViewItem>(), r => r.SubItems[4].Text == "queued");
            }
            finally { Outbox.Provider = null; }
            Assert.Empty(_errors);
        });

        [Fact]
        public void Attendance_screen_clocks_out_and_the_owner_corrects() => Sta(async () =>
        {
            var staff = new AttendanceView(await SignIn("cashier", "C1"));
            var f = Host(staff);
            await staff.LoadData();
            Assert.Equal("You are clocked in today.", staff.Mine.Text);
            Assert.Equal(1, staff.Records.Items.Count);
            await staff.ClockOut();
            Assert.Equal("You are not clocked in today.", staff.Mine.Text);
            Shot(f, "attendance-1-own");

            _t.Sql($"UPDATE attendance SET work_date='{TestService.Date(-1)}', clock_out=NULL, clock_in=strftime('%Y-%m-%dT%H:%M:%fZ','now','-30 hours')");
            var owner = new AttendanceView(await SignIn("owner", "O1"));
            var f2 = Host(owner);
            owner.From.Text = TestService.Date(-1);
            await owner.LoadData();
            Assert.Contains("1 not clocked out", owner.Summary.Text);
            Shot(f2, "attendance-2-flagged");
            Pick(owner.Records, r => r.Text == "cashier");
            Answer(("in", TestService.Date(-1) + " 08:00"), ("out", TestService.Date(-1) + " 16:15"), ("reason", "forgot"));
            await owner.Correct();
            var row = owner.Records.Items.Cast<ListViewItem>().Single(r => r.Text == "cashier");
            Assert.Equal("8:15", row.SubItems[4].Text);
            Assert.StartsWith("Corrected by owner", row.SubItems[5].Text);
            owner.Kind.Current = "month";
            await owner.LoadData();
            Assert.Contains(owner.Totals.Items.Cast<ListViewItem>(), r => r.Text == "cashier" && r.SubItems[3].Text == "8:15");
            Shot(f2, "attendance-3-month");
            Assert.Empty(_errors);
        });

        [Fact]
        public void Targets_screen_sets_targets_and_rate_and_shows_commission() => Sta(async () =>
        {
            await SellOne(qty: 4);
            var view = new TargetsView(await SignIn("owner", "O1"));
            var f = Host(view);
            await view.LoadData();
            Assert.Contains("no target set", view.Shop.Text);
            Answer(("amount", "1,000"));
            await view.SetShopTarget();
            Assert.Contains("Rs 100.00 of Rs 1,000.00 (10%)", view.Shop.Text);
            Pick(view.Staff, r => r.Text == "cashier");
            Answer(("amount", "200"));
            await view.SetStaffTarget();
            Pick(view.Staff, r => r.Text == "cashier");
            Answer(("rate", "2.5"));
            await view.SetRate();
            var row = view.Staff.Items.Cast<ListViewItem>().Single(r => r.Text == "cashier");
            Assert.Equal(new[] { "cashier", "200.00", "100.00", "0.00", "100.00", "50%", "2.50", "2.50" }, row.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text));
            Shot(f, "targets-1");
            Answer(("amount", "abc"));
            await view.SetShopTarget();
            Assert.Single(_errors);
        });

        [Fact]
        public void Dashboard_shows_targets_and_non_moving_items_with_the_full_list() => Sta(async () =>
        {
            await SellOne(qty: 4);
            _t.Stock(qty: 7, cost: 1500);
            var owner = _t.Login("owner", "S9");
            owner.Send("PUT", "/api/v1/targets", new { user_id = 0, amount_cents = 100000 });
            var dash = new DashboardView(await SignIn("owner", "O1"));
            var f = Host(dash);
            await dash.LoadData();
            Assert.Equal(1, dash.Idle.Items.Count);
            Assert.StartsWith("1 item(s) not sold in 90 days, Rs 105.00", dash.IdleNote.Text);
            Assert.Equal("This month: Rs 100.00 of Rs 1,000.00 (10%)", dash.TargetMonth.Text);
            Assert.StartsWith("Today: Rs 100.00 of Rs ", dash.TargetToday.Text);
            f.ClientSize = new Size(1000, 900);
            Shot(f, "dashboard-cards");
            f.ClientSize = new Size(784, 900);
            Shot(f, "dashboard-cards-narrow");

            var open = NonMovingForm.Open;
            string listed = null;
            NonMovingForm.Open = form =>
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-4000, -4000);
                form.Show();
                listed = form.List.Items[0].Text;
                Shot(form, "dashboard-non-moving-list");
                form.Close();
            };
            try { await dash.ShowNonMoving(); }
            finally { NonMovingForm.Open = open; }
            Assert.Equal("IT2", listed);
            Assert.Empty(_errors);
        });
    }
}
