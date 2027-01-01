using System.Collections.Generic;
using Newtonsoft.Json;

namespace Madara.Shared
{
    // ── Customers, pay later and loyalty (WP-A) ──────────────────────────────
    public class CustomerDto
    {
        public int Id; public string Name; public string Phone; public string Dob; public string Address;
        [JsonProperty("consent_history")] public bool ConsentHistory;
        [JsonProperty("consent_refill")] public bool ConsentRefill;
        [JsonProperty("consent_promo")] public bool ConsentPromo;
        public bool Active; public bool Anonymised;
        /// <summary>Set by "new customer" when an earlier, removed record was brought back instead.</summary>
        public bool Restored;
        /// <summary>"standard", "silver", "gold" or "preferred".</summary>
        public string Tier;
        // money and points: zero for assistants and preparers
        [JsonProperty("credit_allowed")] public bool CreditAllowed;
        [JsonProperty("credit_limit_cents")] public long CreditLimitCents;
        [JsonProperty("balance_cents")] public long BalanceCents;
        public long Points;
        /// <summary>What one point takes off a bill; 0 while loyalty is off.</summary>
        [JsonProperty("point_value_cents")] public long PointValueCents;
        public override string ToString() => Name;
    }
    public class CustomerListResponse
    {
        public int Total;
        public List<CustomerDto> Customers = new List<CustomerDto>();
        /// <summary>Bills paid by pay later before customers had accounts.</summary>
        [JsonProperty("no_account_cents")] public long NoAccountCents;
        [JsonProperty("no_account_bills")] public int NoAccountBills;
    }
    /// <summary>A field left null is not changed. The last four are for the owner.</summary>
    public class CustomerRequest
    {
        public string Name; public string Phone; public string Dob; public string Address;
        [JsonProperty("consent_history")] public bool? ConsentHistory;
        [JsonProperty("consent_refill")] public bool? ConsentRefill;
        [JsonProperty("consent_promo")] public bool? ConsentPromo;
        [JsonProperty("credit_allowed")] public bool? CreditAllowed;
        [JsonProperty("credit_limit_cents")] public long? CreditLimitCents;
        public string Tier; public bool? Active;
    }
    public class CustomerBill
    {
        public int Id; [JsonProperty("bill_no")] public string BillNo; [JsonProperty("paid_at")] public string PaidAt; public string Status;
        public string Items; public int Qty; [JsonProperty("net_cents")] public long NetCents;
    }
    public class CustomerHistoryResponse { public int Total; public List<CustomerBill> Bills = new List<CustomerBill>(); }

    public class CustomerPaymentRequest
    {
        [JsonProperty("amount_cents")] public long AmountCents; public string Method;
        [JsonProperty("cheque_no")] public string ChequeNo; [JsonProperty("cheque_date")] public string ChequeDate; public string Bank;
        public string Reference; [JsonProperty("card_last4")] public string CardLast4; [JsonProperty("card_company")] public string CardCompany;
        [JsonProperty("request_id")] public string RequestId;
    }
    public class CustomerPaymentResponse
    {
        public int Id; public string Number; [JsonProperty("amount_cents")] public long AmountCents;
        [JsonProperty("balance_cents")] public long BalanceCents;
    }
    public class AccountEntry
    {
        public int Id; public string Date; public string Type; public string Number; public string Details;
        [JsonProperty("charge_cents")] public long ChargeCents; [JsonProperty("paid_cents")] public long PaidCents;
        [JsonProperty("balance_cents")] public long BalanceCents;
    }
    public class CustomerStatementDto
    {
        public CustomerDto Customer; public string From; public string To;
        [JsonProperty("opening_cents")] public long OpeningCents;
        public List<AccountEntry> Entries = new List<AccountEntry>();
        [JsonProperty("closing_cents")] public long ClosingCents;
    }
    public class RedeemPreviewRequest { [JsonProperty("gross_cents")] public long GrossCents; public long Points; }
    public class RedeemPreview
    {
        public bool Enabled; [JsonProperty("balance_points")] public long BalancePoints;
        [JsonProperty("point_value_cents")] public long PointValueCents;
        [JsonProperty("max_points")] public long MaxPoints;
        [JsonProperty("points")] public long Points; [JsonProperty("discount_cents")] public long DiscountCents;
    }

    public partial class CreditNoteDetail
    {
        /// <summary>Taken off the customer's pay later account instead of cash.</summary>
        [JsonProperty("applied_cents")] public long AppliedCents;
        [JsonProperty("can_apply_cents")] public long CanApplyCents;
    }
}
