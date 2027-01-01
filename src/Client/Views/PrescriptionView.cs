using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>Prescription register (US-09). Only the pharmacist and owner can read entries back.</summary>
    public class PrescriptionView : View
    {
        public override string Title => "Prescriptions";

        internal readonly TextBox Slmc, From, To;
        internal readonly ListView Entries;
        private bool CanRead => Api.Is("pharmacist", "owner");

        public PrescriptionView(Api api) : base(api)
        {
            Slmc = Make.Box(100);
            From = Make.Box(90);
            To = Make.Box(90);
            Entries = Make.Grid("No:80", "Doctor:250", "SLMC:120", "Recorded:160");

            var top = Make.Row(DockStyle.Top, Make.Button("New prescription", () => Run(New), Color.SteelBlue));
            if (CanRead)
            {
                top.Controls.AddRange(new Control[]
                {
                    Make.Field("SLMC", Slmc), Make.Field("From (yyyy-mm-dd)", From, 130), Make.Field("To", To),
                    Make.Button("Search", () => Run(Search)), Make.Button("Open", () => Run(Open))
                });
                if (api.Is("owner")) top.Controls.Add(Make.Button("Delete", () => Run(Delete), Color.Firebrick));
                Entries.ItemActivate += (s, e) => Run(Open);
                Controls.Add(Make.Fill(Entries));
            }
            Controls.Add(top);
        }

        /// <summary>Asks for the details and saves them. Returns the new id, or null if cancelled.</summary>
        internal static async Task<int?> Record(Api api, IList<(int ItemId, string Name)> medicines)
        {
            var fields = new List<Field>
            {
                Field.Text("patient", "Patient name"), Field.Text("age", "Age"), Field.Text("doctor", "Doctor"),
                Field.Text("slmc", "SLMC no"), Field.Text("notes", "Notes")
            };
            for (int i = 0; i < medicines.Count; i++)
            {
                fields.Add(Field.Text("dose" + i, medicines[i].Name + " - dose"));
                fields.Add(Field.Text("days" + i, medicines[i].Name + " - days"));
            }
            var v = Ui.Ask("Prescription", fields.ToArray());
            if (v == null) return null;
            if (v["patient"].Trim() == "") { Ui.Error("Patient name is required."); return null; }

            int? Number(string key)
            {
                if (v[key].Trim() == "") return null;
                if (int.TryParse(v[key], out int n) && n >= 0 && n < 1000) return n;
                throw new ApiException(400, "Age and days must be whole numbers.");
            }

            var request = new CreatePrescriptionRequest
            {
                PatientName = v["patient"], PatientAge = Number("age"), DoctorName = v["doctor"], SlmcNo = v["slmc"], Notes = v["notes"],
                Lines = medicines.Select((m, i) => new PrescriptionLineRequest
                {
                    ItemId = m.ItemId, Dose = v["dose" + i], DurationDays = Number("days" + i) ?? 0
                }).ToList()
            };
            return (int)(await api.Post<JObject>("prescriptions", request))["id"];
        }

        internal async Task New()
        {
            var id = await Record(Api, new List<(int, string)>());
            if (id == null) return;
            Say($"Prescription {id} recorded.");
            if (CanRead) await Search();
        }

        public override void Activated()
        {
            if (CanRead) Run(Search);
        }

        internal async Task Search()
        {
            var r = await Api.Get<JObject>($"prescriptions?slmc_no={Uri.EscapeDataString(Slmc.Text.Trim())}" +
                                           $"&from={Uri.EscapeDataString(From.Text.Trim())}&to={Uri.EscapeDataString(To.Text.Trim())}");
            Entries.Items.Clear();
            foreach (var p in r["prescriptions"])
                Entries.Add(p, p["id"], p["doctor_name"], p["slmc_no"], Fmt.Time((string)p["created_at"]));
            Theme.ApplySort(Entries);
        }

        internal async Task Delete()
        {
            var entry = Entries.Selected<JToken>();
            if (entry == null) { Ui.Error("Choose a prescription in the list first."); return; }
            if (!await OwnerRemove.Ask(Api, $"Delete prescription {entry["id"]}", "The patient, doctor and medicines are erased. Sales are not changed.",
                                       $"prescriptions/{entry["id"]}/delete")) return;
            await Search();
            Say($"Prescription {entry["id"]} deleted.");
        }

        internal async Task Open()
        {
            var entry = Entries.Selected<JToken>();
            if (entry == null) return;
            var p = await Api.Get<JObject>("prescriptions/" + entry["id"]);
            var sheet = new DetailSheet($"Prescription {entry["id"]}").Patient()
                .Field("Patient", p["patient_name"]).Field("Age", p["patient_age"])
                .Field("Doctor", p["doctor_name"]).Field("SLMC no", p["slmc_no"]).Field("Notes", p["notes"]);
            var lines = p["lines"] ?? new JArray();
            if (lines.Any())
            {
                sheet.Section("Medicines").Columns("Medicine", "Dose", "Days:r");
                foreach (var l in lines) sheet.Row(l["name"], l["dose"], l["duration_days"]);
            }
            Ui.Details(sheet);
        }
    }
}
