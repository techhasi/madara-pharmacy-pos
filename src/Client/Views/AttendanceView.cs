using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;

namespace Madara.Client.Views
{
    /// <summary>Who worked when (US-41). Everyone sees their own; the owner sees all and can correct.</summary>
    public class AttendanceView : View
    {
        public override string Title => "Attendance";

        internal readonly TextBox From, To;
        internal readonly ListView Records, Totals;
        internal readonly FilterBar Kind;
        internal readonly Label Mine, Summary;
        private readonly CardPanel _records, _totals;
        private AttendanceReport _report = new AttendanceReport();

        public AttendanceView(Api api) : base(api)
        {
            From = Make.Box(96, () => Run(LoadData));
            To = Make.Box(96, () => Run(LoadData));
            To.Text = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            From.Text = To.Text.Substring(0, 7) + "-01";
            Records = Make.Grid("Staff:160", "Date:100", "In:70", "Out:70", "Hours:70:r", "Note:260");
            Totals = Make.Grid("Staff:200", "Period:120", "Days:70:r", "Hours:90:r");
            Kind = new FilterBar(() => ShowRows(), ("", "Records"), ("day", "Hours per day"), ("month", "Hours per month"));
            Mine = Make.Label("", true);
            Summary = Make.Label("");

            var top = Make.Row(DockStyle.Top, Make.Field("From", From), Make.Field("To", To),
                Theme.KeyHint(Make.Button("Show", () => Run(LoadData), Theme.Accent), "F3"), Theme.KeyHint(Make.Button("Clock out", () => Run(ClockOut)), "F5"));
            if (api.Is("owner")) top.Controls.Add(Theme.KeyHint(Make.Button("Correct record", () => Run(Correct)), "Enter"));
            if (api.Is("owner")) top.Controls.Add(Theme.KeyHint(Make.Button("Remove record", () => Run(Remove), Color.Firebrick), "Del"));

            _records = Make.Fill(Records);
            _totals = Make.Fill(Totals);
            Controls.Add(_records);
            Controls.Add(_totals);
            Controls.Add(Kind);
            Controls.Add(top);
            Controls.Add(Make.Row(DockStyle.Top, Mine));
            Controls.Add(Make.Row(DockStyle.Bottom, Summary));
            foreach (var list in new[] { Records, Totals }) Theme.KeepColumnsFitted(list);
            if (api.Is("owner")) Records.ItemActivate += (s, e) => Run(Correct);
        }

        public override void Activated() => Run(LoadData);

        public override bool HandleKey(Keys key)
        {
            if (key == Keys.F5) { Run(ClockOut); return true; }
            if (key == Keys.Delete && Records.Focused && Api.Is("owner")) { Run(Remove); return true; }
            return false;
        }

        internal static string Hours(int minutes) => $"{minutes / 60}:{minutes % 60:00}";

        private static string Time(string utc, string day)
        {
            if (utc == null) return "";
            string local = Fmt.Time(utc);
            // a shift that ran past midnight shows the day it ended
            return local.Length == 16 && local.StartsWith(day) ? local.Substring(11) : local;
        }

        internal async Task LoadData()
        {
            _report = await Api.Get<AttendanceReport>($"attendance?from={Uri.EscapeDataString(From.Text.Trim())}&to={Uri.EscapeDataString(To.Text.Trim())}");
            Mine.Text = _report.ClockedIn ? "You are clocked in today." : "You are not clocked in today.";
            ShowRows();
        }

        private void ShowRows()
        {
            bool records = Kind.Current == "";
            _records.Visible = records;
            _totals.Visible = !records;
            Records.Items.Clear();
            Totals.Items.Clear();
            foreach (var a in _report.Records)
            {
                string note = a.Flagged ? "Not clocked out - owner to correct"
                    : a.CorrectedBy != null ? $"Corrected by {a.CorrectedBy}: {a.Reason}"
                    : a.ClockOut == null ? "Still in" : "";
                var row = Records.Add(a, a.Name, a.WorkDate, Time(a.ClockIn, a.WorkDate), Time(a.ClockOut, a.WorkDate),
                    a.ClockOut == null ? "" : Hours(a.Minutes), note);
                if (a.Flagged) row.BackColor = Theme.TintOrange;
            }
            foreach (var t in Kind.Current == "month" ? _report.Months : _report.Days)
                Totals.Add(t, t.Name, t.Period, t.Days, Hours(t.Minutes));
            var list = records ? Records : Totals;
            Theme.ApplySort(list);
            Theme.FitColumns(list);
            int flagged = _report.Records.Count(a => a.Flagged);
            Summary.Text = _report.Records.Count == 0 ? "No attendance records in these dates."
                : $"{_report.Records.Count} record(s)" + (flagged > 0 ? $", {flagged} not clocked out" : "");
        }

        internal async Task ClockOut()
        {
            if (!Ui.ConfirmDestructive("Clock out now?")) return;
            await Api.Post<object>("attendance/clock-out", new { });
            Say("Clocked out.");
            await LoadData();
        }

        internal async Task Remove()
        {
            var a = Records.Selected<AttendanceRecord>();
            if (a == null) { Ui.Error("Choose a record in the Records list first."); return; }
            if (!await OwnerRemove.Ask(Api, $"Remove {a.Name}, {a.WorkDate}", "The day's hours are worked out without it.", $"attendance/{a.Id}/delete")) return;
            await LoadData();
            Say("Record removed.");
        }

        internal async Task Correct()
        {
            var a = Records.Selected<AttendanceRecord>();
            if (a == null) { Ui.Error("Choose a record in the Records list first."); return; }
            string Local(string utc) => utc == null ? a.WorkDate + " " : Fmt.Time(utc);
            var v = Ui.Ask($"Correct {a.Name}, {a.WorkDate}", new[]
            {
                Field.Text("in", "Clock in (yyyy-MM-dd HH:mm)", Local(a.ClockIn)),
                Field.Text("out", "Clock out (yyyy-MM-dd HH:mm)", Local(a.ClockOut)),
                Field.Text("reason", "Reason")
            });
            if (v == null) return;
            await Api.Put<object>("attendance/" + a.Id, new AttendanceCorrection { ClockIn = v["in"], ClockOut = v["out"], Reason = v["reason"] });
            Say("Record corrected.");
            await LoadData();
        }
    }
}
