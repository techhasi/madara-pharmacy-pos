using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Client;
using Madara.Client.Views;
using Madara.Service;
using Madara.Shared;
using Newtonsoft.Json.Linq;
using Xunit;
using View = Madara.Client.View;

namespace Madara.Tests
{
    /// <summary>Runs only when infra/package/retake-guide-shots.ps1 asks for the pictures.</summary>
    public sealed class GuideShotsFactAttribute : FactAttribute
    {
        public GuideShotsFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MADARA_GUIDE_SHOTS")))
                Skip = "takes the owner guide pictures: run infra/package/retake-guide-shots.ps1";
        }
    }

    /// <summary>
    /// The pictures in docs/owner-guide: every tab of the side menu and a few pop-ups, from sample data only.
    /// MADARA_GUIDE_DATA is a folder filled by MadaraService --seed-demo; it is written to, so give it a throwaway one.
    /// </summary>
    [Collection(UiTests.Screens)]
    public sealed class GuideShots
    {
        private const int MaxBytes = 150 * 1000;
        private static readonly Size Window = new Size(1366, 768);

        // the number of the tab's heading in the guides, and its anchor
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            { "Dashboard", "04-dashboard" }, { "Slip", "05-sale" }, { "Cashier", "06-cashier" }, { "Dispense", "07-dispense" },
            { "Returns", "08-return" }, { "Bills", "09-bills" }, { "Claim bills", "10-claims" }, { "Labels", "11-labels" },
            { "Customers", "12-customers" }, { "Accounts", "13-paylater" }, { "Items", "14-products" },
            { "Stock adjustment", "15-adjust" }, { "Stock count", "16-count" }, { "Goods received", "17-grn" },
            { "Purchase orders", "18-po" }, { "Reorder", "19-reorder" }, { "Price update", "20-price" },
            { "Suppliers", "21-suppliers" }, { "Expiring", "22-expiry" }, { "Prescriptions", "23-rx" },
            { "Cheques and banking", "24-cheques" }, { "Attendance", "25-attendance" }, { "Targets", "26-targets" },
            { "Reports", "27-reports" }, { "Medicine sales", "28-medsales" }, { "Users", "29-users" },
            { "Settings", "30-settings" }, { "Messages", "31-messages" }
        };

        private readonly string _out = Environment.GetEnvironmentVariable("MADARA_GUIDE_SHOTS");
        private readonly List<string> _problems = new List<string>(), _taken = new List<string>();
        private string _url;

        [GuideShotsFact]
        public void Take_the_owner_guide_pictures()
        {
            string data = Environment.GetEnvironmentVariable("MADARA_GUIDE_DATA");
            Assert.True(File.Exists(Path.Combine(data ?? "", "madara.db")), "MADARA_GUIDE_DATA must be a seeded sample data folder");
            Directory.CreateDirectory(_out);

            // nothing of this PC's own (printer names, log, terminal) may show in a picture
            PrinterChoice.FilePath = Path.Combine(data, "guide-printer.txt");
            TerminalChoice.FilePath = Path.Combine(data, "guide-devices.txt");
            Madara.Client.Program.LogFile = Path.Combine(data, "guide-client.log");
            Ui.Error = m => _problems.Add(m);
            Ui.Info = _ => { };
            Ui.Confirm = _ => true;
            Ui.Ask = Ui.ShowForm;
            Ui.Details = DetailsDialog.ShowSheet;
            GrnLineForm.Open = form => form.ShowDialog();
            Printing.Print = (title, doc) => true;

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            _url = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
            listener.Stop();
            var host = new ServiceHost();
            host.Start(data, _url + "/", workers: false);
            try { Sta(Take); }
            finally { host.Dispose(); }

            Assert.True(_problems.Count == 0, "the screens reported:\n" + string.Join("\n", _problems));
        }

        private async Task Take()
        {
            await Login();

            // the owner's dashboard first, before this tool adds its own bills
            var owner = await SignIn("owner", "1111", "OFFICE");
            using (var main = Open(owner))
            {
                var view = await Tab(main, "Dashboard");
                Save(main, Names[view.Title]);
            }

            var (billNo, waiting) = await SaleScreen();
            await CashierScreen(waiting);

            using (var main = Open(owner))
            {
                var titles = Descendants(main).OfType<View>().Select(v => v.Title).ToList();
                foreach (var button in MenuButtons(main))
                {
                    var view = await Press(main, button);
                    if (view.Title == "Dashboard" || view.Title == "Slip" || view.Title == "Cashier") continue;
                    try { await Show(main, view, billNo); }
                    catch (Exception ex) { _problems.Add(view.Title + ": " + ex.Message); }
                }
                foreach (var missing in Names.Keys.Except(titles)) _problems.Add("no screen called " + missing);
            }
        }

        private async Task Login()
        {
            using (var form = new LoginForm(new ClientConfig { Station = "COUNTER-1" }))
            {
                OffScreen(form);
                form.Show();
                await Settle();
                Save(form, "01-login");
            }
        }

        /// <summary>The assistant's sale with two items; returns a paid bill and a slip still waiting at the cashier.</summary>
        private async Task<(string Bill, string Slip)> SaleScreen()
        {
            var assistant = await SignIn("assistant", "2222", "COUNTER-1");
            var cashier = await SignIn("cashier", "3333", "CASHIER");
            var current = await cashier.Get<JObject>("shifts/current");
            if ((int?)current["id"] == null) await cashier.Post<JObject>("shifts/open", new OpenShiftRequest { OpeningCashCents = 500000 });

            using (var main = Open(assistant))
            {
                var sale = (SlipView)await Tab(main, "Slip");
                var found = (await assistant.Get<ItemSearchResponse>("items/search?limit=50&q=a")).Items
                    .Where(i => i.AvailableQty > 20 && i.SellingPriceCents > 0).Take(2).ToList();
                Assert.Equal(2, found.Count);

                async Task Fill()
                {
                    foreach (var item in found)
                    {
                        await sale.DoSearch(item.Code);
                        sale.Items.Items.Cast<ListViewItem>().First(r => ((ItemDto)r.Tag).Id == item.Id).Selected = true;
                        sale.Qty.Text = "2";
                        await sale.AddSelected();
                    }
                }
                async Task<string> SaveSlip()
                {
                    var before = await Slips(cashier);
                    await sale.Confirm();
                    return (await Slips(cashier)).Except(before).Single();
                }

                await Fill();
                sale.Cart.Items[0].Selected = true;
                await Settle();
                Save(main, Names["Slip"]);
                string first = await SaveSlip();
                await Fill();
                string second = await SaveSlip();

                var slip = (await cashier.Get<JObject>("slips?slip_no=" + first))["slips"][0];
                var bill = await cashier.Post<BillResponse>("bills", new CreateBillRequest
                {
                    SlipId = (int)slip["id"], Type = "retail",
                    Payments = { new PaymentRequest { Method = "cash", AmountCents = (long)slip["total_cents"] } }
                });
                return (bill.BillNo, second);
            }
        }

        private static async Task<List<string>> Slips(Api api)
            => ((JArray)(await api.Get<JObject>("slips?status=open"))["slips"]).Select(s => (string)s["slip_no"]).ToList();

        private async Task CashierScreen(string slip)
        {
            using (var main = Open(await SignIn("cashier", "3333", "CASHIER")))
            {
                var cashier = (CashierView)await Tab(main, "Cashier");
                cashier.SlipNo.Text = slip;
                await cashier.LoadSlip();
                await Settle();
                Save(main, Names["Cashier"]);

                // the card companies as large tiles
                Descendants(cashier).OfType<FlatButton>().Single(b => "card".Equals(b.Tag)).PerformClick();
                await Settle();
                Save(main, Names["Cashier"] + "-card");
            }
        }

        /// <summary>Puts something to read on the owner's screen, takes it, and any pop-up that goes with it.</summary>
        private async Task Show(MainForm main, View view, string billNo)
        {
            string name = Names.TryGetValue(view.Title, out var known) ? known : "99-" + view.Title.ToLowerInvariant().Replace(' ', '-');
            switch (view)
            {
                case DispenseView dispense:
                    dispense.BillNo.Text = billNo;
                    await dispense.LoadBill();
                    break;
                case CreditNoteView returns:
                    returns.BillNo.Text = billNo;
                    await returns.LoadBill();
                    break;
                case ClaimView claims:
                    claims.BillNo.Text = billNo;
                    await claims.FindBill();
                    claims.Patient.Text = "Sample Patient";
                    claims.Age.Text = "45";
                    claims.Doctor.Text = "Dr. Sample";
                    break;
                case LabelView labels:
                    labels.Search.Text = "para";
                    await labels.Find();
                    SelectFirst(labels.Items);
                    break;
                case CustomersView customers:
                    SelectFirst(customers.Customers);
                    await Settle();
                    await customers.LoadHistory(false);
                    break;
                case CustomerAccountsView accounts:
                    SelectFirst(accounts.Accounts);
                    await Settle();
                    await accounts.ShowStatement();
                    break;
                case StockAdjustmentView adjust:
                    adjust.Search.Text = "amoxicillin 500";
                    await adjust.Find();
                    // the first batch by expiry is often sold out: show one with stock
                    for (int i = 0; i < adjust.Batches.Items.Count; i++)
                        if (!adjust.Batches.Items[i].ToString().EndsWith("(0)")) { adjust.Batches.SelectedIndex = i; break; }
                    break;
                case GrnView grn:
                    await Settle();
                    if (grn.Suppliers.Items.Count > 0) grn.Suppliers.SelectedIndex = 0;
                    grn.InvoiceNo.Text = "INV-1001";
                    break;
                case PurchaseOrderView orders:
                    SelectFirst(orders.Orders);
                    break;
                case PriceUpdateView price:
                    price.All.Checked = true;
                    price.Selling.Text = "5";
                    await price.ShowPreview();
                    break;
                case SuppliersView suppliers:
                    SelectFirst(suppliers.Accounts);
                    break;
                case PrescriptionView prescriptions:
                    await prescriptions.Search();
                    break;
            }
            await Settle();
            Save(main, name);

            switch (view)
            {
                case BillsView bills:
                    SelectFirst(bills.List);
                    await Popup(main, name + "-details", () => bills.Details());
                    break;
                case ItemsView items:
                    SelectFirst(items.List);
                    await Popup(main, name + "-batches", () => items.Batches());
                    break;
                case GrnView grn:
                    var item = (await (await SignIn("owner", "1111", "OFFICE")).Get<ItemSearchResponse>("items/search?limit=1&q=para")).Items.First();
                    grn.Item.Text = item.Code;
                    await Popup(main, name + "-line", () => grn.AddLine(), dialog =>
                    {
                        if (!(dialog is GrnLineForm line)) return;
                        line.Box("received").Text = "10";
                        line.Box("ordered").Text = "10";
                        line.Box("batch").Text = "SAMPLE-01";
                        line.Box("expiry").Text = "12/28";
                        line.Box("cost").Text = "8.00";
                    });
                    break;
                case UserView users:
                    await Popup(main, name + "-new", () => users.New());
                    break;
                case SettingsView settings:
                    settings.Sections.Single(b => b.Text.StartsWith("SMS")).PerformClick();
                    await Settle();
                    Assert.Equal("", settings.SmsToken.Text);
                    Save(main, name + "-sms");
                    break;
            }
        }

        private static void SelectFirst(ListView list)
        {
            if (list.Items.Count > 0) list.Items[0].Selected = true;
        }

        // ── windows ──────────────────────────────────────────────────────────
        private async Task<Api> SignIn(string user, string pin, string station)
        {
            var api = new Api(_url, station);
            await api.Login(user, pin);
            return api;
        }

        private static void OffScreen(Form form)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            form.ShowInTaskbar = false;
        }

        private static MainForm Open(Api api)
        {
            var main = new MainForm(api);
            OffScreen(main);
            main.Size = Window;
            main.Show();
            return main;
        }

        private static IEnumerable<Control> Descendants(Control root)
            => root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));

        private static List<FlatButton> MenuButtons(MainForm main)
            => Descendants(main).OfType<FlatButton>().Where(b => b.Kind == ButtonKind.Navigation).ToList();

        private static async Task<View> Press(MainForm main, FlatButton button)
        {
            await Settle();
            button.PerformClick();
            var view = Descendants(main).OfType<View>().Single(v => v.Visible);
            await view.Pending;
            await Settle();
            return view;
        }

        private static async Task<View> Tab(MainForm main, string title)
        {
            await Settle();
            var views = Descendants(main).OfType<View>().ToList();
            var menu = views.Single(v => v.Title == title).MenuText;
            return await Press(main, MenuButtons(main).Single(b => b.Text == menu));
        }

        /// <summary>Time for replies to arrive and be drawn.</summary>
        private static Task Settle() => Task.Delay(700);

        /// <summary>Opens a modal pop-up, photographs it once it has settled and closes it with nothing saved.</summary>
        private async Task Popup(MainForm main, string name, Func<Task> open, Action<Form> fill = null)
        {
            bool seen = false;
            int ticks = 0;
            using (var timer = new System.Windows.Forms.Timer { Interval = 400 })
            {
                timer.Tick += (s, e) =>
                {
                    var dialog = Application.OpenForms.Cast<Form>().LastOrDefault(f => f != main && f.Visible && f.Modal);
                    if (dialog == null) return;
                    if (ticks++ == 0) { dialog.Location = new Point(-4000, -4000); fill?.Invoke(dialog); return; }
                    if (ticks < 3 || seen) return;
                    seen = true;
                    Save(dialog, name, wholeWindow: true);
                    dialog.DialogResult = DialogResult.Cancel;
                };
                timer.Start();
                await open();
                for (int i = 0; i < 10 && !seen; i++) await Task.Delay(400);
                timer.Stop();
            }
            if (!seen) _problems.Add("no pop-up for " + name);
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private void Save(Form form, string name, bool wholeWindow = false)
        {
            form.Update();
            using (var whole = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(whole, new Rectangle(0, 0, form.Width, form.Height));
                var origin = form.PointToScreen(Point.Empty);
                var area = wholeWindow ? new Rectangle(Point.Empty, form.Size)
                    : new Rectangle(new Point(origin.X - form.Left, origin.Y - form.Top), form.ClientSize);
                using (var picture = whole.Clone(area, PixelFormat.Format24bppRgb))
                    Write(picture, Path.Combine(_out, name + ".png"));
            }
            _taken.Add(name);
        }

        /// <summary>A PNG under the size limit: 256 colours when full colour is too big, then smaller.</summary>
        private static void Write(Bitmap picture, string path)
        {
            picture.Save(path, ImageFormat.Png);
            if (new FileInfo(path).Length <= MaxBytes) return;
            for (double scale = 1; scale > 0.4; scale -= 0.1)
            {
                using (var sized = new Bitmap(picture, (int)(picture.Width * scale), (int)(picture.Height * scale)))
                using (var indexed = Indexed(sized))
                    indexed.Save(path, ImageFormat.Png);
                if (new FileInfo(path).Length <= MaxBytes) return;
            }
        }

        private static Bitmap Indexed(Bitmap source)
        {
            var pixels = new int[source.Width * source.Height];
            var bits = source.LockBits(new Rectangle(Point.Empty, source.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
            source.UnlockBits(bits);

            var palette = pixels.GroupBy(p => p).OrderByDescending(g => g.Count()).Take(256).Select(g => Color.FromArgb(g.Key)).ToArray();
            var nearest = new Dictionary<int, byte>();
            byte Nearest(int argb)
            {
                if (nearest.TryGetValue(argb, out var at)) return at;
                var c = Color.FromArgb(argb);
                int best = int.MaxValue;
                for (int i = 0; i < palette.Length; i++)
                {
                    int r = c.R - palette[i].R, g = c.G - palette[i].G, b = c.B - palette[i].B, far = r * r + g * g + b * b;
                    if (far < best) { best = far; at = (byte)i; }
                }
                return nearest[argb] = at;
            }

            var result = new Bitmap(source.Width, source.Height, PixelFormat.Format8bppIndexed);
            var colours = result.Palette;
            for (int i = 0; i < palette.Length; i++) colours.Entries[i] = palette[i];
            result.Palette = colours;
            var to = result.LockBits(new Rectangle(Point.Empty, result.Size), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
            var row = new byte[to.Stride];
            for (int y = 0; y < source.Height; y++)
            {
                for (int x = 0; x < source.Width; x++) row[x] = Nearest(pixels[y * source.Width + x]);
                Marshal.Copy(row, 0, to.Scan0 + y * to.Stride, row.Length);
            }
            result.UnlockBits(to);
            return result;
        }

        private static void Sta(Func<Task> body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    SetProcessDPIAware();       // as the program does, so a scaled display does not blur the pictures
                    Application.EnableVisualStyles();
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (s, e) => failure = e.Exception;
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    var task = body();
                    while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(2); }
                    task.GetAwaiter().GetResult();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromMinutes(5)), "taking the pictures hung");
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
