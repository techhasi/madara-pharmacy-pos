using System.Collections.Generic;
using Newtonsoft.Json;

namespace Madara.Shared
{
    /// <summary>A paid in / out typed by hand in a shift still open, which the owner may reverse.</summary>
    public class OpenCashMovement
    {
        public int Id;
        [JsonProperty("shift_id")] public int ShiftId;
        public string Cashier, Type, Reason, At;
        [JsonProperty("amount_cents")] public long AmountCents;
    }

    public class OpenCashMovementList { public List<OpenCashMovement> Movements = new List<OpenCashMovement>(); }

    public class CashReverseRequest { public string Reason; [JsonProperty("request_id")] public string RequestId; }
}
