using System.Threading.Tasks;
using Madara.Shared;

namespace Madara.Client
{
    /// <summary>Tells the service that something was printed, so that reprints are on record (OQ-213).</summary>
    internal static class PrintLog
    {
        /// <summary>Called after the page has gone to the printer; a failure is shown and does not stop the work.</summary>
        internal static async Task Add(Api api, string kind, string reference, int itemId = 0, int billLineId = 0, string medicine = null)
        {
            if (api == null) return;
            try
            {
                await api.Post<object>("print-log", new PrintLogRequest
                {
                    Kind = kind, Reference = reference, ItemId = itemId, BillLineId = billLineId, Medicine = medicine
                });
            }
            catch (ApiException ex) { Ui.Error("Printed, but the print was not recorded: " + ex.Message); }
        }
    }
}
