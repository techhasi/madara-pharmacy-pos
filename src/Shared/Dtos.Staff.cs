using System.Collections.Generic;
using Newtonsoft.Json;

namespace Madara.Shared
{
    // ── WP-E: messages, attendance, targets and commission, claims, dashboard ──

    public class MessageRequest
    {
        public string Channel; [JsonProperty("customer_id")] public int? CustomerId; public string Phone; public string Kind; public string Body;
    }
    public class MessageDto
    {
        public int Id; public string Channel; public string Kind; [JsonProperty("customer_id")] public int? CustomerId;
        public string Phone; public string Body; public string Status; public int Attempts;
        [JsonProperty("last_error")] public string LastError; [JsonProperty("created_at")] public string CreatedAt; [JsonProperty("sent_at")] public string SentAt;
    }
    public class MessageList
    {
        /// <summary>Null while no SMS or WhatsApp provider is set.</summary>
        public string Provider;
        [JsonProperty("owner_phone_set")] public bool OwnerPhoneSet;
        public List<MessageDto> Messages = new List<MessageDto>();
    }

    /// <summary>The SMS (Bloomwire) settings. The token itself is never sent back.</summary>
    public class SmsSettingsDto
    {
        public bool Enabled;
        [JsonProperty("sender_id")] public string SenderId; [JsonProperty("promo_sender_id")] public string PromoSenderId;
        [JsonProperty("token_set")] public bool TokenSet;
        /// <summary>Why nothing is being sent, or null.</summary>
        public string Problem;
        /// <summary>Older messages waiting for the owner to say whether to send them.</summary>
        [JsonProperty("held_count")] public int HeldCount;
    }
    public class SmsSettingsRequest
    {
        public bool Enabled;
        [JsonProperty("sender_id")] public string SenderId; [JsonProperty("promo_sender_id")] public string PromoSenderId;
        /// <summary>Blank keeps the saved token.</summary>
        public string Token;
    }
    public class SmsTestSendRequest { public string Phone; }
    public class SmsTestResult { public string Message; }

    /// <summary>The end-of-day figures of one date.</summary>
    public class ClosingMessageDto
    {
        public string Date; public string Text;
        public int Bills; [JsonProperty("sales_cents")] public long SalesCents;
        [JsonProperty("returns_cents")] public long ReturnsCents;
        public List<NamedAmount> Methods = new List<NamedAmount>();
        [JsonProperty("cancelled_bills")] public int CancelledBills; [JsonProperty("cancelled_cents")] public long CancelledCents;
        [JsonProperty("expected_cash_cents")] public long ExpectedCashCents; [JsonProperty("counted_cash_cents")] public long CountedCashCents;
        [JsonProperty("open_shifts")] public int OpenShifts;
    }

    public class AttendanceRecord
    {
        public int Id; [JsonProperty("user_id")] public int UserId; public string Name; [JsonProperty("work_date")] public string WorkDate;
        /// <summary>UTC, as other times.</summary>
        [JsonProperty("clock_in")] public string ClockIn; [JsonProperty("clock_out")] public string ClockOut;
        public int Minutes;
        /// <summary>Left open after midnight; the owner corrects it.</summary>
        public bool Flagged;
        [JsonProperty("corrected_by")] public string CorrectedBy; public string Reason;
    }
    public class AttendanceTotal { [JsonProperty("user_id")] public int UserId; public string Name; public string Period; public int Days; public int Minutes; }
    public class AttendanceReport
    {
        public string From; public string To;
        /// <summary>The asking person is clocked in today.</summary>
        [JsonProperty("clocked_in")] public bool ClockedIn;
        public List<AttendanceRecord> Records = new List<AttendanceRecord>();
        public List<AttendanceTotal> Days = new List<AttendanceTotal>();
        public List<AttendanceTotal> Months = new List<AttendanceTotal>();
    }
    public class AttendanceCorrection
    {
        /// <summary>Local time, yyyy-MM-dd HH:mm.</summary>
        [JsonProperty("clock_in")] public string ClockIn; [JsonProperty("clock_out")] public string ClockOut;
        public string Reason;
    }

    public class TargetRequest { public string Month; [JsonProperty("user_id")] public int UserId; [JsonProperty("amount_cents")] public long AmountCents; }
    public class StaffTarget { [JsonProperty("user_id")] public int UserId; public string Name; [JsonProperty("target_cents")] public long TargetCents; [JsonProperty("rate_bps")] public int RateBps; }
    public class TargetList
    {
        public string Month; [JsonProperty("shop_cents")] public long ShopCents;
        public List<StaffTarget> Staff = new List<StaffTarget>();
    }
    public class CommissionRateRequest { [JsonProperty("user_id")] public int UserId; [JsonProperty("rate_bps")] public int RateBps; }
    public class CommissionRow
    {
        [JsonProperty("user_id")] public int UserId; public string Name;
        [JsonProperty("sales_cents")] public long SalesCents; [JsonProperty("returns_cents")] public long ReturnsCents;
        [JsonProperty("net_cents")] public long NetCents; [JsonProperty("rate_bps")] public int RateBps;
        [JsonProperty("commission_cents")] public long CommissionCents;
    }
    public class CommissionReport { public string From; public string To; public List<CommissionRow> Staff = new List<CommissionRow>(); }

    public class NonMovingItem
    {
        [JsonProperty("item_id")] public int ItemId; public string Code; public string Name; public int Qty;
        [JsonProperty("value_cents")] public long ValueCents; [JsonProperty("last_sold")] public string LastSold;
    }
    public class NonMovingSummary
    {
        public int Days; public int Count; [JsonProperty("value_cents")] public long ValueCents;
        public List<NonMovingItem> Items = new List<NonMovingItem>();
    }
    public class TargetProgress
    {
        public string Month; [JsonProperty("month_target_cents")] public long MonthTargetCents;
        [JsonProperty("month_net_cents")] public long MonthNetCents;
        [JsonProperty("today_target_cents")] public long TodayTargetCents; [JsonProperty("today_net_cents")] public long TodayNetCents;
    }
    public partial class DashboardDto
    {
        [JsonProperty("non_moving")] public NonMovingSummary NonMoving;
        public TargetProgress Targets;
    }

    public class InsurerDto { public int Id; public string Name; public bool Active = true; }
    public class InsurerList { public List<InsurerDto> Insurers = new List<InsurerDto>(); }
    public class ClaimRequest
    {
        [JsonProperty("bill_id")] public int? BillId; [JsonProperty("bill_no")] public string BillNo;
        [JsonProperty("patient_name")] public string PatientName; public string Doctor;
        /// <summary>Whole years.</summary>
        [JsonProperty("patient_age")] public int? PatientAge;
    }
    public class ClaimDto
    {
        public int Id; [JsonProperty("claim_no")] public string ClaimNo; [JsonProperty("created_at")] public string CreatedAt;
        [JsonProperty("patient_name")] public string PatientName; public string Doctor;
        /// <summary>Null on a claim made before the age was asked for.</summary>
        [JsonProperty("patient_age")] public int? PatientAge;
        [JsonProperty("bill_id")] public int BillId; [JsonProperty("bill_no")] public string BillNo;
        [JsonProperty("bill_date")] public string BillDate; [JsonProperty("bill_status")] public string BillStatus;
        [JsonProperty("gross_cents")] public long GrossCents; [JsonProperty("discount_cents")] public long DiscountCents;
        [JsonProperty("net_cents")] public long NetCents; [JsonProperty("returns_cents")] public long ReturnsCents;
        public List<BillLineDto> Lines = new List<BillLineDto>();
        public ShopDto Shop;
        [JsonProperty("print_count")] public int PrintCount;
        [JsonProperty("fully_returned")] public bool FullyReturned;
        /// <summary>Set on the answer to a print: this is not the first copy.</summary>
        public bool Copy;
    }
    public class ClaimList { public List<ClaimDto> Claims = new List<ClaimDto>(); }
}
