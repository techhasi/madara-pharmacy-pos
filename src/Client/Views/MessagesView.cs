using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>The SMS / WhatsApp outbox and the end-of-day summary (US-40). Owner only.</summary>
    public class MessagesView : View
    {
        public override string Title => "Messages";

        internal readonly ListView List;
        internal readonly Label Provider, Summary;
        internal readonly TextBox Date, ClosingText;
        private ClosingMessageDto _closing;

        public MessagesView(Api api) : base(api)
        {
            List = Make.Grid("To:95", "Written:115", "By:60", "Kind:70", "Status:70", "Tries:45:r", "Message:150");
            Provider = new Label { Dock = DockStyle.Top, Height = 28, Font = Theme.Strong, TextAlign = ContentAlignment.MiddleLeft };
            Summary = Make.Label("");
            Date = Make.Box(96, () => Run(ShowClosing));
            Date.Text = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            ClosingText = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Card, BorderStyle = BorderStyle.None, TabStop = false };

            var closing = new CardPanel { Dock = DockStyle.Right, Width = 270, Padding = new Padding(10) };
            closing.Controls.Add(ClosingText);
            closing.Controls.Add(Make.Row(DockStyle.Top, Make.Field("Date", Date), Theme.KeyHint(Make.Button("Show", () => Run(ShowClosing)), "F3"),
                Theme.KeyHint(Make.Button("Print", () => Run(PrintClosing)), "F9"), Theme.KeyHint(Make.Button("Send to owner", () => Run(SendClosing)), "F6")));
            closing.Controls.Add(new Label { Text = "Closing summary", Dock = DockStyle.Top, Height = 26, Font = Theme.Strong });

            var outbox = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 10, 0) };
            outbox.Controls.Add(Make.Fill(List));
            outbox.Controls.Add(Make.Row(DockStyle.Top, Theme.KeyHint(Make.Button("New message", () => Run(New), Theme.Accent), "F2"),
                Theme.KeyHint(Make.Button("Cancel message", () => Run(Cancel)), "F8"), Theme.KeyHint(Make.Button("Try again", () => Run(Retry)), "F4"),
                Theme.KeyHint(Make.Button("Refresh", () => Run(LoadData)), "F5")));
            outbox.Controls.Add(Make.Row(DockStyle.Bottom, Summary));

            Controls.Add(outbox);
            Controls.Add(closing);
            Controls.Add(Provider);
            ColumnFit.Keep(List, 6, 150, "Tries", "By", "Kind");
            List.ItemActivate += (s, e) =>
            {
                var m = List.Selected<MessageDto>();
                if (m == null) return;
                var sheet = new DetailSheet("Message").Field("To", m.Phone).Field("Status", m.Status);
                if (m.LastError != null) sheet.Field("Error", m.LastError);
                Ui.Details(sheet.Section("Text").Text(m.Body));
            };
        }

        public override void Activated() => Run(async () => { await LoadData(); await ShowClosing(); });

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.F2) { Run(New); return true; }
            if (key == Keys.F5) { Run(LoadData); return true; }
            return false;
        }

        internal async Task LoadData()
        {
            var r = await Api.Get<MessageList>("messages");
            Provider.Text = (r.Provider == null ? "Provider not set - messages wait in the list and nothing is sent." : "Sending through " + r.Provider)
                          + (r.OwnerPhoneSet ? "" : "  No owner's mobile in Settings.");
            Provider.ForeColor = r.Provider == null ? Theme.Warning : Theme.Good;
            List.Items.Clear();
            foreach (var m in r.Messages)
            {
                string written = Fmt.Time(m.CreatedAt);
                var row = List.Add(m, m.Phone, written.Length == 16 ? written.Substring(5) : written, m.Channel, m.Kind, m.Status, m.Attempts, Short(m.Body));
                if (m.Status == "failed") row.ForeColor = Theme.Danger;
                else if (m.Status == "cancelled") row.ForeColor = Theme.Muted;
            }
            Theme.ApplySort(List);
            ColumnFit.Fit(List);
            Summary.Text = r.Messages.Count == 0 ? "No messages yet." : $"{r.Messages.Count(m => m.Status == "queued")} waiting, {r.Messages.Count} listed. Double-click one for the whole text and any problem.";
        }

        /// <summary>The start of a long text, so the list needs no sideways scrolling.</summary>
        private static string Short(string text)
        {
            text = (text ?? "").Replace("\r", "").Replace('\n', ' ');
            return text.Length <= 14 ? text : text.Substring(0, 12) + "...";
        }

        internal async Task New()
        {
            var v = Ui.Ask("New message", new[]
            {
                Field.Choice("channel", "Send by", new[] { "sms", "whatsapp" }),
                Field.Choice("kind", "Kind", new[] { "message", "promotion", "refill" }),
                Field.Text("phone", "Phone number"), Field.Text("body", "Message")
            });
            if (v == null) return;
            await Api.Post<object>("messages", new MessageRequest { Channel = v["channel"], Kind = v["kind"], Phone = v["phone"], Body = v["body"] });
            Say("Message added to the list.");
            await LoadData();
        }

        private async Task Change(string action, string done)
        {
            var m = List.Selected<MessageDto>();
            if (m == null) { Ui.Error("Choose a message first."); return; }
            await Api.Post<object>($"messages/{m.Id}/{action}", new { });
            Say(done);
            await LoadData();
        }

        internal Task Cancel() => Change("cancel", "Message cancelled.");
        internal Task Retry() => Change("retry", "Message will be tried again.");

        private string DateQuery => "?date=" + Uri.EscapeDataString(Date.Text.Trim());

        internal async Task ShowClosing()
        {
            _closing = null;
            ClosingText.Text = "";
            _closing = await Api.Get<ClosingMessageDto>("reports/closing-message" + DateQuery);
            ClosingText.Text = _closing.Text;
        }

        internal async Task PrintClosing()
        {
            await ShowClosing();
            var doc = new List<PrintLine> { Printing.LogoLine(), new PrintLine("DAY SUMMARY", bold: true, center: true) };
            doc.AddRange(_closing.Text.Replace("\r", "").Split('\n').Select(line => new PrintLine(line)));
            if (!Printing.TryPrint("Day summary " + _closing.Date, doc)) return;
            await PrintLog.Add(Api, "day_summary", _closing.Date);
        }

        internal async Task SendClosing()
        {
            await Api.Post<object>("reports/closing-message/send" + DateQuery, new { });
            Say("Closing summary added to the list.");
            await LoadData();
        }
    }
}
