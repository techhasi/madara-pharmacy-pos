using System.Threading.Tasks;
using Madara.Shared;
using Newtonsoft.Json.Linq;

namespace Madara.Client.Views
{
    /// <summary>The owner's "remove this" and "reverse this": a reason, a yes, then the service.</summary>
    internal static class OwnerRemove
    {
        /// <summary>True when it was done.</summary>
        internal static async Task<bool> Ask(Api api, string what, string warning, string path)
        {
            var v = Ui.Ask(what, new[] { Field.Text("reason", "Reason (no patient or customer names)") });
            if (v == null) return false;
            string reason = v["reason"].Trim();
            if (reason == "") { Ui.Error("Type the reason first."); return false; }
            if (!Ui.ConfirmDestructive($"{what}?\n{warning}")) return false;
            await api.Post<JObject>(path, new CancelRequest { Reason = reason });
            return true;
        }
    }
}
