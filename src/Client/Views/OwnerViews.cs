using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Staff accounts and PINs.</summary>
    public class UserView : View
    {
        public override string Title => "Users";
        private static readonly string[] Roles = { "assistant", "preparer", "cashier", "pharmacist", "owner" };

        internal readonly ListView Users;
        private const string StockFlag = "Chosen staff: products, goods received, stock, cost, wholesale";

        public UserView(Api api) : base(api)
        {
            Users = Make.Grid("Username:160", "Name:200", "Roles:300", "Active:70", "Stock and cost:130");
            Controls.Add(Make.Fill(Users));
            Controls.Add(Make.Row(DockStyle.Top, Make.Button("New user", () => Run(New)), Theme.KeyHint(Make.Button("Edit / reset PIN", () => Run(Edit)), "Enter"),
                Theme.KeyHint(Make.Button("Remove user", () => Run(Remove), Color.Firebrick), "Del")));
            Users.ItemActivate += (s, e) => Run(Edit);
        }

        public override void Activated() => Run(LoadData);

        public override bool HandleKey(Keys key)
        {
            if (key != Keys.Delete || !Users.Focused) return false;
            Run(Remove);
            return true;
        }

        /// <summary>The user can no longer sign in; their bills and shifts keep their name.</summary>
        internal async Task Remove()
        {
            var user = Users.Selected<UserDto>();
            if (user == null) { Ui.Error("Choose a user first."); return; }
            if (!user.Active) { Ui.Info($"{user.DisplayName} is already removed."); return; }
            if (!Ui.ConfirmDestructive($"Remove {user.DisplayName}? They can no longer sign in. Past bills are kept. " +
                    "To bring them back, add them again with the same username and full name.")) return;
            await Api.Post<JObject>($"users/{user.Id}/deactivate", new { });
            await LoadData();
            Say(user.DisplayName + " removed.");
        }

        internal async Task LoadData()
        {
            var r = await Api.Get<JObject>("users");
            Users.Items.Clear();
            foreach (var u in r["users"].Select(t => t.ToObject<UserDto>()))
                Users.Add(u, u.Username, u.DisplayName, string.Join(", ", u.Roles), u.Active ? "yes" : "no", u.Roles.Contains("owner") || u.CanManageStock ? "yes" : "no");
            Theme.ApplySort(Users);
        }

        /// <summary>A tick box for each role; a person may hold several.</summary>
        private static IEnumerable<Field> RoleTicks(ICollection<string> held)
            => Roles.Select(r => Field.Flag("role_" + r, "Role: " + r, held != null && held.Contains(r)));

        private static List<string> Ticked(Dictionary<string, string> v) => Roles.Where(r => v["role_" + r] == "1").ToList();

        internal async Task New()
        {
            var v = Ui.Ask("New user", new[]
            {
                Field.Text("username", "Username"), Field.Text("name", "Full name"),
                Field.Password("pin", "PIN (4-6 digits)")
            }.Concat(RoleTicks(null)).Concat(new[] { Field.Flag("stock", StockFlag) }).ToArray());
            if (v == null) return;
            await Api.Post<UserDto>("users", new UserRequest { Username = v["username"], DisplayName = v["name"], Roles = Ticked(v), Pin = v["pin"], CanManageStock = v["stock"] == "1" });
            await LoadData();
        }

        internal async Task Edit()
        {
            var user = Users.Selected<UserDto>();
            if (user == null) return;
            var v = Ui.Ask("Edit " + user.Username, new[]
            {
                Field.Text("name", "Full name", user.DisplayName),
                Field.Password("pin", "New PIN (blank = keep)"), Field.Flag("active", "Active", user.Active)
            }.Concat(RoleTicks(user.Roles)).Concat(new[] { Field.Flag("stock", StockFlag, user.CanManageStock) }).ToArray());
            if (v == null) return;
            await Api.Patch<UserDto>("users/" + user.Id, new UserRequest
            {
                DisplayName = v["name"], Roles = Ticked(v), Pin = v["pin"] == "" ? null : v["pin"], Active = v["active"] == "1", CanManageStock = v["stock"] == "1"
            });
            await LoadData();
        }
    }

    /// <summary>Shop settings as a form under a section menu, plus this counter's receipt printer.</summary>
    public partial class SettingsView : View
    {
        public override string Title => "Settings";

        private static readonly (string Section, string Key, string Label)[] Known =
        {
            ("Sales rules", "slip_expiry_minutes", "Minutes an unpaid slip holds stock"),
            ("Sales rules", "quote_valid_days", "Days a quotation stays valid"),
            ("Sales rules", "max_discount_pct_bps", "Discount allowed without owner approval (%)"),
            ("Sales rules", "assistant_can_create_credit_notes", "Assistants may make credit notes"),
            ("Sales rules", "card_companies", "Card companies (one per line)"),
            ("Stock", "expiry_alert_days", "Warn this many days before expiry"),
            ("Stock", "expiry_alert_bands", "Expiry screen bands in days (e.g. 30,60,90)"),
            ("Receipt", "shop_name", "Shop name"),
            ("Receipt", "shop_address", "Shop address"),
            ("Receipt", "shop_phone", "Shop telephone"),
            ("Receipt", "shop_email", "Shop email"),
            ("Receipt", "receipt_header", "Heading on the receipt"),
            ("Receipt", "receipt_footer", "Last line on the receipt"),
            ("Labels", "label_frequencies", "How often (one per line)"),
            ("Labels", "label_sides", "Eye / ear sides (one per line)"),
            ("Labels", "label_meals", "Meal times (one per line)"),
            ("Labels", "label_instructions", "Quick-pick phrases (one per line)"),
            ("Labels", "label_syrup_instructions", "Syrup / liquid template phrases"),
            ("Labels", "label_drops_instructions", "Eye / ear drops template phrases"),
            ("Backup", "backup_drive_folder", "Google Drive folder on the main PC (blank = none)"),
            ("Backup", "backup_second_folder", "Second PC or disk folder (blank = none)"),
            ("Backup", "backup_keep_days", "Daily backups kept on the main PC (days)"),
            ("Backup", "backup_hours", "Hourly backups between (07:00-22:00)"),
            ("Backup", "backup_rclone_remote", "rclone remote (advanced, blank = none)"),
            // WP-B
            ("Stock", "reorder_sales_days", "Reorder: days of sales looked at"),
            ("Stock", "reorder_cover_days", "Reorder: days of stock to keep"),
            // WP-E
            ("Sales rules", "owner_phone", "Owner's mobile for the closing message (blank = none)"),
            ("Stock", "non_moving_days", "Days without a sale before an item is non-moving"),
            // WP-D
            ("Phone", "phone_access_enabled", "Phone pages on the shop network"),
            // WP-A
            ("Customers", "loyalty_cents_per_point", "Rupees spent to earn 1 point (0 = off)"),
            ("Customers", "loyalty_point_value_cents", "Value of 1 point (Rs)"),
            ("Customers", "receipt_show_customer", "Customer name on the receipt"),
        };
        private const string PrinterSection = "Printer", DefaultPrinter = "Windows default printer";

        /// <summary>The current section's settings; its selected row is what Change edits.</summary>
        internal readonly ListView Settings;
        // stored in basis points, cents and 1/0; typed as a percentage, rupees and a tick
        private static bool IsPercent(string key) => key == "max_discount_pct_bps";
        private static bool IsMoney(string key) => key == "loyalty_cents_per_point" || key == "loyalty_point_value_cents";
        private static bool IsTick(string key)
            => key == "assistant_can_create_credit_notes" || key == "phone_access_enabled" || key == "receipt_show_customer";

        /// <summary>A stored value as the owner reads it.</summary>
        private static string Shown(string key, string stored)
        {
            if (!(IsPercent(key) || IsMoney(key)) || !long.TryParse(stored, NumberStyles.None, CultureInfo.InvariantCulture, out long n)) return stored;
            return (n / 100m).ToString(IsPercent(key) || n % 100 == 0 ? "0.##" : "0.00", CultureInfo.InvariantCulture);
        }

        /// <summary>What was typed as it is stored; false for a percentage or amount that cannot be.</summary>
        private static bool TryStored(string key, string typed, out string stored)
        {
            stored = typed;
            if (!(IsPercent(key) || IsMoney(key))) return true;
            // hundredths as a whole number: cents of a rupee, or basis points of a percent
            if (!Money.TryParse(IsPercent(key) ? typed.Trim().TrimEnd('%') : typed, out long n) || IsPercent(key) && n > 10000) return false;
            stored = n.ToString(CultureInfo.InvariantCulture);
            return true;
        }
        internal readonly List<FlatButton> Sections = new List<FlatButton>();
        /// <summary>The form's inputs by setting key. Unsaved typing is kept while moving between sections.</summary>
        internal readonly Dictionary<string, TextBox> Inputs = new Dictionary<string, TextBox>();
        internal readonly List<RadioButton> Printers = new List<RadioButton>();

        private readonly FlowLayoutPanel _form, _printers;
        private readonly Label _title;
        internal readonly Label LastBackup = new Label { AutoSize = true, Margin = new Padding(4, 8, 4, 4) };
        private JToken _all;
        /// <summary>The printer option as first shown; only a different one is written to this PC.</summary>
        private string _shownPrinter;
        private string _section = "Sales rules";

        public SettingsView(Api api) : base(api)
        {
            Settings = Make.Grid("Setting:340", "Value:300");
            Theme.DisableSort(Settings);
            Settings.Visible = false;

            var menu = new Panel { Dock = DockStyle.Left, Width = 160 };
            var names = Known.Select(k => k.Section).Distinct().Concat(new[] { SmsSection, "Other", PrinterSection, FavouriteSection }).ToList();
            foreach (var name in Enumerable.Reverse(names))
            {
                var button = new FlatButton { Text = name, Dock = DockStyle.Fill, Kind = ButtonKind.Tile };
                button.Click += (s, e) => { _section = name; ShowSection(); };
                var slot = new Panel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(0, 0, 0, 5) };      // all ten on a 1280x720 screen
                slot.Controls.Add(button);
                menu.Controls.Add(slot);
                Sections.Insert(0, button);
            }
            // lower still (150% scaling leaves less) the rows are shortened, so that the last one is not cut off
            menu.SizeChanged += (s, e) =>
            {
                int high = Math.Max(34, Math.Min(44, menu.ClientSize.Height / names.Count));
                foreach (Control slot in menu.Controls) slot.Height = high;
            };

            _title = new Label { Dock = DockStyle.Top, Height = 34, Font = Theme.Heading };
            _form = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };
            _form.SizeChanged += (s, e) => Widen();
            _printers = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Visible = false };
            var card = new CardPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12) };
            card.Controls.Add(_form);
            card.Controls.Add(_printers);
            card.Controls.Add(Settings);
            card.Controls.Add(FavouritePanel());
            card.Controls.Add(SmsPanel());
            card.Controls.Add(_title);

            var save = Make.Button("Save", () => Run(Save), Color.DarkGreen);
            save.AutoSize = false;
            save.Dock = DockStyle.Left;        // where the other screens have it
            save.Width = 130;
            var bar = new Panel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(0, 0, 0, 8) };
            bar.Controls.Add(save);

            Controls.Add(card);
            Controls.Add(new Panel { Dock = DockStyle.Left, Width = 12 });
            Controls.Add(menu);
            Controls.Add(bar);
            ShowSection();
        }

        public override void Activated() => Run(LoadData);

        internal async Task LoadData()
        {
            var r = await Api.Get<JObject>("settings");
            _all = r["settings"];
            var backup = await Api.Get<JObject>("backup/status");
            string last = (string)backup["targets"]?["local"]?["last_success"];
            LastBackup.Text = "Last backup: " + (last == null ? "never" : Fmt.LocalTime(last));
            foreach (var old in _fields.Values) old.Dispose();
            _fields.Clear();
            Inputs.Clear();
            foreach (var s in _all)
                Inputs[(string)s["key"]] = new TextBox { Multiline = IsList((string)s["key"]), Text = Shown((string)s["key"], (string)s["value"]), Font = Theme.Input };
            await LoadSms();
            ShowSection();
        }

        private static string SectionOf(string key) => Known.FirstOrDefault(k => k.Key == key).Section ?? "Other";
        private static string LabelOf(string key) => Known.FirstOrDefault(k => k.Key == key).Label ?? key;

        private readonly Dictionary<string, FieldPanel> _fields = new Dictionary<string, FieldPanel>();

        private void ShowSection()
        {
            foreach (var button in Sections) button.Current = button.Text == _section;
            bool printer = _section == PrinterSection;
            _title.Text = printer ? "Receipt printer for this counter" : _section == "Labels" ? "Dosage labels" : _section;
            bool favourites = _section == FavouriteSection;
            bool sms = _section == SmsSection;
            _printers.Visible = printer;
            _form.Visible = !printer && !favourites && !sms;
            ShowFavourites(favourites);
            _smsPanel.Visible = sms;
            if (printer) ShowPrinters();

            Settings.Items.Clear();
            _form.SuspendLayout();
            _form.Controls.Clear();
            foreach (var s in _all ?? new JArray())
            {
                string key = (string)s["key"];
                if (SectionOf(key) != _section) continue;
                Settings.Add(s, LabelOf(key), s["value"]);
                var input = Inputs[key];
                if (!_fields.TryGetValue(key, out var field) || !field.Contains(input))
                    _fields[key] = field = SettingField(key, input);
                _form.Controls.Add(field);
            }
            if (_section == "Backup") _form.Controls.Add(LastBackup);
            if (!printer && _all != null && _form.Controls.Count == 0)
                _form.Controls.Add(new Label { Text = "Nothing to set here.", AutoSize = true, ForeColor = Theme.Muted });
            _ = Settings.Handle;       // a hidden list only keeps its selection once it has a handle
            _form.ResumeLayout();
            Widen();
        }

        /// <summary>Two columns when there is room for both, otherwise one.</summary>
        private void Widen()
        {
            int room = _form.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            if (room <= 0) return;
            int columns = room >= 660 ? 2 : 1, width = Math.Min(460, room / columns - 8);
            foreach (var field in _form.Controls.OfType<FieldPanel>()) field.Width = width;
        }

        private void ShowPrinters()
        {
            if (Printers.Count > 0) return;
            var installed = new List<string>();
            try { installed.AddRange(System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>()); }
            catch (System.ComponentModel.Win32Exception) { Say("Windows could not list the printers. Is the print spooler running?"); }

            string chosen = PrinterChoice.Load();
            if (chosen != "" && !installed.Contains(chosen)) chosen = "";
            foreach (var name in new[] { "" }.Concat(installed))
            {
                var option = new RadioButton { Text = name == "" ? DefaultPrinter : name, Tag = name, Checked = name == chosen, AutoSize = true, UseMnemonic = false, Margin = new Padding(4, 4, 4, 4) };
                Printers.Add(option);
                _printers.Controls.Add(option);
            }
            _shownPrinter = chosen;
            var test = Make.Button("Print test page", TestPrint);
            test.Margin = new Padding(4, 12, 4, 4);
            _printers.Controls.Add(test);
            AddLabelPrinter(installed);
        }

        /// <summary>False when the choice could not be written; the user has been told.</summary>
        private bool SavePrinter()
        {
            var option = Printers.FirstOrDefault(p => p.Checked);
            if (option == null) return true;
            try
            {
                PrinterChoice.Save((string)option.Tag);
                _shownPrinter = (string)option.Tag;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Ui.Error("Could not save the printer choice: " + ex.Message);
                return false;
            }
        }

        private void TestPrint()
        {
            if (!SavePrinter()) return;
            if (!Printing.Print("Test page", Printing.TestPage(PrinterChoice.Load())))
            {
                Say("The test page was not printed.");
                return;
            }
            Say("Test page sent. This printer is now used for receipts on this PC.");
        }

        /// <summary>Writes every changed setting, and the printer choice for this PC.</summary>
        internal async Task Save()
        {
            if (SmsChanged || _sms?.Problem != null) await SaveSms();      // saving lets a refused account try again
            if (LabelPrinters != null && LabelShown != _shownLabel) SaveLabelPrinter();
            // a saved printer that is unplugged today shows as the default: leave it unless another is picked
            var picked = Printers.FirstOrDefault(p => p.Checked);
            if (picked != null && ((string)picked.Tag != _shownPrinter || !File.Exists(PrinterChoice.FilePath))) SavePrinter();
            var changed = (_all ?? new JArray()).Select(s => (Key: (string)s["key"], Old: (string)s["value"]))
                                                .Where(s => Inputs[s.Key].Text != Shown(s.Key, s.Old)).ToList();
            var values = new List<(string Key, string Value)>();
            foreach (var s in changed)
            {
                if (!TryStored(s.Key, Inputs[s.Key].Text, out string value))
                {
                    Ui.Error(LabelOf(s.Key) + ": enter " + (IsPercent(s.Key) ? "a percentage from 0 to 100" : "an amount in rupees")
                             + ", with at most 2 decimals.");
                    return;
                }
                values.Add((s.Key, value));
            }
            // one at a time: a refused value stops here with the typing still on screen
            foreach (var s in values) await Put(s.Key, s.Value);
            if (changed.Count > 0) await LoadData();
            Say("Settings saved.");
        }

        private Task Put(string key, string value)
            => Api.Put<JObject>("settings/" + Uri.EscapeDataString(key), new UpdateSettingRequest { Value = value });

        /// <summary>Edits the selected setting in a pop-up.</summary>
        internal async Task Change()
        {
            var setting = Settings.Selected<JToken>();
            if (setting == null) return;
            string key = (string)setting["key"];
            var v = Ui.Ask(Settings.SelectedItems[0].Text, new[] { Field.Text("value", "Value", (string)setting["value"]) });
            if (v == null) return;
            await Put(key, v["value"]);
            await LoadData();
        }
    }
}
