using System.Collections.Generic;
using Newtonsoft.Json;

namespace Madara.Shared
{
    // ── Auth ──────────────────────────────────────────────────────────────────
    public class LoginRequest  { public string Username; public string Pin; public string Station; }
    public class LoginResponse { public string Token; public UserDto User; [JsonProperty("shift_id")] public int? ShiftId; [JsonProperty("expires_at")] public string ExpiresAt; }
    public class UserDto       { public int Id; public string Username; [JsonProperty("display_name")] public string DisplayName; public string Role; public bool Active; [JsonProperty("created_at")] public string CreatedAt; [JsonProperty("can_manage_stock")] public bool CanManageStock; [JsonProperty("roles")] public List<string> Roles; }

    // ── Items ────────────────────────────────────────────────────────────────
    public class ItemSearchResponse { public int Total; public List<ItemDto> Items = new List<ItemDto>(); [JsonProperty("barcode_item_id")] public int? BarcodeItemId; }
    public class ItemDto
    {
        public int Id; public string Code; public string Name; [JsonProperty("generic_name")] public string GenericName;
        public string Manufacturer; [JsonProperty("rack_location")] public string RackLocation;
        [JsonProperty("pack_size")] public int PackSize; [JsonProperty("unit_name")] public string UnitName;
        [JsonProperty("is_schedule3")] public bool IsSchedule3;
        [JsonProperty("selling_price_cents")] public long SellingPriceCents;
        [JsonProperty("wholesale_price_cents")] public long WholesalePriceCents;
        [JsonProperty("on_hand_qty")] public int OnHandQty;
        [JsonProperty("nearest_expiry")] public string NearestExpiry;
        [JsonProperty("available_qty")] public int AvailableQty;
        [JsonProperty("cost_cents")] public long? CostCents;
        /// <summary>The printed retail price of this item is per unit rather than per pack, as last received.</summary>
        [JsonProperty("mrp_per_unit")] public bool MrpPerUnit;
    }
    public class BatchDto
    {
        public int Id; [JsonProperty("batch_no")] public string BatchNo;
        [JsonProperty("expiry_date")] public string ExpiryDate;
        [JsonProperty("remaining_qty")] public int RemainingQty;
        [JsonProperty("available_qty")] public int AvailableQty;
        [JsonProperty("cost_cents")] public long? CostCents;
        /// <summary>Units set aside as damaged; never part of the sellable figures above.</summary>
        [JsonProperty("damaged_qty")] public int DamagedQty;
        /// <summary>Of the remaining units, those that came free: bonus units and expiry replacements.</summary>
        [JsonProperty("free_qty")] public int FreeQty;
    }

    public class ItemRow : ItemDto
    {
        [JsonProperty("damaged_qty")] public int DamagedQty;
        /// <summary>Of the on-hand units, those that came free.</summary>
        [JsonProperty("free_qty")] public int FreeQty;
        [JsonProperty("min_stock")] public int MinStock;
        [JsonProperty("expired_qty")] public int ExpiredQty;
        [JsonProperty("expiring_qty")] public int ExpiringQty;
    }
    public class ItemCounts { public int All; public int Low; public int Out; public int Expiring; public int Expired; public int Inactive; }
    public class ItemListResponse { public int Total; public ItemCounts Counts = new ItemCounts(); public List<ItemRow> Items = new List<ItemRow>(); }

    // ── Bill list and dashboard ──────────────────────────────────────────────
    public class BillRow
    {
        public int Id; [JsonProperty("bill_no")] public string BillNo; public string Status; [JsonProperty("paid_at")] public string PaidAt;
        [JsonProperty("net_cents")] public long NetCents; public string Cashier; public int Units; public string Methods;
        [JsonProperty("order_no")] public int? OrderNo;
        /// <summary>"normal" (retail) or "wholesale".</summary>
        public string Type;
    }
    public class BillListResponse { public List<BillRow> Bills = new List<BillRow>(); public Dictionary<string, int> Counts = new Dictionary<string, int>(); }

    public class DaySales    { public string Date; [JsonProperty("net_cents")] public long NetCents; public int Bills; }
    public class NamedAmount { public string Name; public long Value; }
    public class StockAlert  { public string Name; [JsonProperty("on_hand")] public int OnHand; [JsonProperty("min_stock")] public int MinStock; }
    public class ExpiryAlert { public string Name; [JsonProperty("batch_no")] public string BatchNo; [JsonProperty("expiry_date")] public string ExpiryDate; public int Qty; }

    public partial class DashboardDto
    {
        [JsonProperty("net_today_cents")] public long NetTodayCents;
        [JsonProperty("net_yesterday_cents")] public long NetYesterdayCents;
        [JsonProperty("returns_today_cents")] public long ReturnsTodayCents;
        [JsonProperty("bills_today")] public int BillsToday;
        [JsonProperty("to_dispense")] public int ToDispense;
        [JsonProperty("open_slips")] public int OpenSlips;
        [JsonProperty("low_count")] public int LowCount;
        [JsonProperty("out_count")] public int OutCount;
        [JsonProperty("expiring_count")] public int ExpiringCount;
        [JsonProperty("expired_count")] public int ExpiredCount;
        [JsonProperty("backup_state")] public string BackupState;
        [JsonProperty("backup_stale")] public bool BackupStale;
        public List<DaySales> Week = new List<DaySales>();
        public List<NamedAmount> Methods = new List<NamedAmount>();
        [JsonProperty("top_items")] public List<NamedAmount> TopItems = new List<NamedAmount>();
        [JsonProperty("stock_alerts")] public List<StockAlert> StockAlerts = new List<StockAlert>();
        public List<ExpiryAlert> Expiry = new List<ExpiryAlert>();
    }

    // ── Slips ────────────────────────────────────────────────────────────────
    public class CreateSlipRequest
    {
        [JsonProperty("prescription_id")] public int? PrescriptionId; public List<SlipLineRequest> Lines = new List<SlipLineRequest>();
        public bool Wholesale; [JsonProperty("buyer_name")] public string BuyerName;
        /// <summary>Park the sale as a held sale instead of sending it to the cashier.</summary>
        public bool Hold; [JsonProperty("hold_name")] public string HoldName;
        /// <summary>The held sale this one was resumed from; its reserved stock passes to the new slip.</summary>
        [JsonProperty("resumed_slip_id")] public int? ResumedSlipId;
        [JsonProperty("customer_id")] public int? CustomerId;
    }
    public class SlipLineRequest    { [JsonProperty("item_id")] public int ItemId; [JsonProperty("batch_id")] public int BatchId; public int Qty; [JsonProperty("unit_price_cents")] public long UnitPriceCents; }
    public class SlipResponse       { public int Id; [JsonProperty("slip_no")] public string SlipNo; public string Status; [JsonProperty("expires_at")] public string ExpiresAt; public List<SlipLineDto> Lines = new List<SlipLineDto>(); public bool Wholesale; [JsonProperty("buyer_name")] public string BuyerName; [JsonProperty("customer_id")] public int? CustomerId; [JsonProperty("customer_name")] public string CustomerName; }
    public class SlipLineDto        { public int Id; [JsonProperty("item_id")] public int ItemId; [JsonProperty("batch_id")] public int BatchId; public int Qty; [JsonProperty("unit_price_cents")] public long UnitPriceCents; public string Name; [JsonProperty("batch_no")] public string BatchNo; [JsonProperty("expiry_date")] public string ExpiryDate; [JsonProperty("mrp_cents")] public long? MrpCents; }
    public class CancelRequest      { public string Reason; }

    // ── Bills ────────────────────────────────────────────────────────────────
    public class CreateBillRequest
    {
        [JsonProperty("slip_id")] public int SlipId;
        public string Type;
        [JsonProperty("discount_type")] public string DiscountType;
        [JsonProperty("discount_value")] public int DiscountValue;
        [JsonProperty("discount_reason")] public string DiscountReason;
        [JsonProperty("override_username")] public string OverrideUsername;
        [JsonProperty("override_pin")] public string OverridePin;
        /// <summary>Left out it is the slip's customer; 0 takes the customer off the bill.</summary>
        [JsonProperty("customer_id")] public int? CustomerId;
        public List<PaymentRequest> Payments = new List<PaymentRequest>();
    }
    public class PaymentRequest { public string Method; [JsonProperty("amount_cents")] public long AmountCents; public string Reference; [JsonProperty("card_last4")] public string CardLast4; [JsonProperty("card_company")] public string CardCompany; }
    public class BillResponse   { public int Id; [JsonProperty("bill_no")] public string BillNo; public string Status; [JsonProperty("gross_cents")] public long GrossCents; [JsonProperty("net_cents")] public long NetCents; [JsonProperty("change_cents")] public long ChangeCents; [JsonProperty("paid_at")] public string PaidAt; [JsonProperty("order_no")] public int? OrderNo; }
    public class DispenseRequest  { public string Notes; }
    public class DispenseResponse { public int Id; public string Status; [JsonProperty("dispensed_at")] public string DispensedAt; [JsonProperty("pharmacist_id")] public int PharmacistId; }
    public class BillCancelRequest { public string Reason; [JsonProperty("return_to_stock")] public bool ReturnToStock; }

    public class BillDetail : BillResponse
    {
        [JsonProperty("discount_cents")] public long DiscountCents;
        [JsonProperty("discount_reason")] public string DiscountReason;
        public string Cashier;
        [JsonProperty("dispensed_at")] public string DispensedAt;
        [JsonProperty("returned_in_full")] public bool ReturnedInFull;
        [JsonProperty("fully_returned")] public bool FullyReturned;
        [JsonProperty("prescription_deleted")] public bool PrescriptionDeleted;
        public string Type;
        [JsonProperty("buyer_name")] public string BuyerName;
        [JsonProperty("receipt_header")] public string ReceiptHeader;
        [JsonProperty("receipt_footer")] public string ReceiptFooter;
        [JsonProperty("customer_id")] public int? CustomerId;
        /// <summary>Only when the owner lets the receipt name the customer.</summary>
        [JsonProperty("customer_name")] public string CustomerName;
        public List<BillLineDto> Lines = new List<BillLineDto>();
        public List<PaymentRequest> Payments = new List<PaymentRequest>();
        public ShopDto Shop;
    }
    public class ShopDto
    {
        [JsonProperty("shop_name")] public string Name; [JsonProperty("shop_address")] public string Address;
        [JsonProperty("shop_phone")] public string Phone; [JsonProperty("shop_email")] public string Email;
        /// <summary>The shop-wide expiry bands in days, e.g. "30,60,90", for colouring at the sale screen.</summary>
        [JsonProperty("expiry_alert_bands")] public string ExpiryBands;
    }
    public class BillLineDto
    {
        [JsonProperty("item_id")] public int ItemId; [JsonProperty("batch_id")] public int BatchId; public string Name;
        [JsonProperty("batch_no")] public string BatchNo; [JsonProperty("expiry_date")] public string ExpiryDate; public int Qty;
        [JsonProperty("unit_price_cents")] public long UnitPriceCents; [JsonProperty("line_total_cents")] public long LineTotalCents;
        /// <summary>Printed retail price (MRP) of one unit of this batch; null when the delivery recorded none.</summary>
        [JsonProperty("mrp_cents")] public long? MrpCents;
        public int Id;                      // the bill line, where a bill is read
    }

    // ── Credit notes ─────────────────────────────────────────────────────────
    public class CreditRefundRequest { [JsonProperty("amount_cents")] public long AmountCents; [JsonProperty("request_id")] public string RequestId; }
    public class CreditRefund { [JsonProperty("amount_cents")] public long AmountCents; public string By; public string At; }
    public partial class CreditNoteDetail : CreditNoteResponse
    {
        public string Reason;
        [JsonProperty("issued_at")] public string IssuedAt;
        [JsonProperty("bill_no")] public string BillNo;
        [JsonProperty("refunded_cents")] public long RefundedCents;
        [JsonProperty("balance_cents")] public long BalanceCents;
        /// <summary>The most the caller may give in cash now; the balance unless capped or held for the owner.</summary>
        [JsonProperty("refundable_cents")] public long RefundableCents;
        [JsonProperty("cap_reason")] public string CapReason;
        public string Warning;
        public List<CreditRefund> Refunds = new List<CreditRefund>();
    }
    public class CardCompanyList { public List<string> Companies = new List<string>(); }
    /// <summary>Card takings for one card company.</summary>
    public class CardTotal { public string Company; public int Bills; [JsonProperty("amount_cents")] public long AmountCents; }
    public class ShiftCloseResponse
    {
        public int Id; public string Cashier; public int Bills;
        [JsonProperty("opened_at")] public string OpenedAt;
        [JsonProperty("closed_at")] public string ClosedAt;
        [JsonProperty("opening_cash_cents")] public long OpeningCashCents;
        [JsonProperty("cash_in_cents")] public long CashInCents;
        [JsonProperty("card_in_cents")] public long CardInCents;
        public List<CardTotal> Cards = new List<CardTotal>();
        [JsonProperty("refunds_cents")] public long RefundsCents;
        [JsonProperty("paid_in_cents")] public long PaidInCents;
        /// <summary>Paid out other than refunds, which are counted above.</summary>
        [JsonProperty("paid_out_cents")] public long PaidOutCents;
        [JsonProperty("petty_cents")] public long PettyCents;
        [JsonProperty("expense_cents")] public long ExpenseCents;
        [JsonProperty("supplier_bills_cents")] public long SupplierBillsCents;
        [JsonProperty("expected_cash_cents")] public long ExpectedCashCents;
        [JsonProperty("counted_cash_cents")] public long CountedCashCents;
        [JsonProperty("variance_cents")] public long VarianceCents;
    }
    public class CreditNoteRequest { [JsonProperty("original_bill_id")] public int? OriginalBillId; public string Reason; public List<CreditLineRequest> Lines = new List<CreditLineRequest>(); }
    public class CreditLineRequest { [JsonProperty("item_id")] public int ItemId; [JsonProperty("batch_id")] public int? BatchId; public int Qty; [JsonProperty("unit_price_cents")] public long UnitPriceCents; [JsonProperty("return_stock")] public bool ReturnStock; }
    public class CreditNoteResponse
    {
        public int Id; [JsonProperty("cn_no")] public string CnNo; [JsonProperty("total_cents")] public long TotalCents; public string Status;
        /// <summary>Removed products brought back because units of them were returned to stock.</summary>
        [JsonProperty("brought_back")] public List<string> BroughtBack = new List<string>();
        /// <summary>Products switched off for sale that got units back; they stay off.</summary>
        [JsonProperty("switched_off")] public List<string> SwitchedOff = new List<string>();
    }

    // ── Catalogue, users, cash ───────────────────────────────────────────────
    public class CreateItemRequest
    {
        public string Code; public string Name; [JsonProperty("generic_name")] public string GenericName;
        [JsonProperty("unit_name")] public string UnitName; [JsonProperty("pack_size")] public int PackSize; public string Barcode;
        [JsonProperty("is_schedule3")] public bool IsSchedule3; [JsonProperty("is_non_returnable")] public bool IsNonReturnable;
        [JsonProperty("allowed_discount_bps")] public int AllowedDiscountBps;
        /// <summary>The rest of the edit form, saved with the new item. Owner and chosen staff only.</summary>
        public UpdateItemRequest Details;
    }
    public class CreateSupplierRequest { public string Name; public string Phone; public string Address; [JsonProperty("credit_days")] public int? CreditDays; [JsonProperty("cheque_payee")] public string ChequePayee; [JsonProperty("credit_limit_cents")] public long? CreditLimitCents; }
    /// <summary>What goods received shows about a supplier. A limit of 0 means none.</summary>
    public class SupplierCreditDto
    {
        [JsonProperty("outstanding_cents")] public long OutstandingCents;
        [JsonProperty("credit_limit_cents")] public long CreditLimitCents;
        [JsonProperty("last_grn_no")] public int? LastGrnNo;
    }
    public class UserRequest { public string Username; [JsonProperty("display_name")] public string DisplayName; public string Pin; public string Role; public bool? Active; [JsonProperty("can_manage_stock")] public bool? CanManageStock; [JsonProperty("roles")] public List<string> Roles; }
    public class CashMovementRequest { public string Type; [JsonProperty("amount_cents")] public long AmountCents; public string Reason; [JsonProperty("request_id")] public string RequestId; }

    // ── Prescriptions ────────────────────────────────────────────────────────
    public class CreatePrescriptionRequest
    {
        [JsonProperty("patient_name")] public string PatientName;
        [JsonProperty("patient_age")] public int? PatientAge;
        [JsonProperty("doctor_name")] public string DoctorName;
        [JsonProperty("slmc_no")] public string SlmcNo;
        public string Notes;
        public List<PrescriptionLineRequest> Lines = new List<PrescriptionLineRequest>();
    }
    public class PrescriptionLineRequest { [JsonProperty("item_id")] public int ItemId; public string Dose; [JsonProperty("duration_days")] public int DurationDays; public string Instructions; }

    // ── GRN ──────────────────────────────────────────────────────────────────
    public partial class CreateGrnRequest
    {
        [JsonProperty("supplier_id")] public int SupplierId;
        [JsonProperty("invoice_no")] public string InvoiceNo;
        [JsonProperty("invoice_date")] public string InvoiceDate;
        public List<GrnLineRequest> Lines = new List<GrnLineRequest>();
        /// <summary>The value on the supplier's invoice; left out it is what the lines add up to.</summary>
        [JsonProperty("invoice_total_cents")] public long? InvoiceTotalCents;
        /// <summary>Left out it is the invoice date plus the supplier's credit days.</summary>
        [JsonProperty("due_date")] public string DueDate;
        // as printed on the invoice; a figure given must match the lines. InvoiceTotalCents is the net.
        [JsonProperty("invoice_gross_cents")] public long? InvoiceGrossCents;
        /// <summary>All discounts on the invoice, those of the lines included.</summary>
        [JsonProperty("invoice_discount_cents")] public long? InvoiceDiscountCents;
        /// <summary>The part of the discount that belongs to no line.</summary>
        [JsonProperty("extra_discount_cents")] public long ExtraDiscountCents;
        /// <summary>VAT shown on the invoice, on top of gross less discount (open question OQ-79).</summary>
        [JsonProperty("vat_cents")] public long VatCents;
        /// <summary>The invoice is marked as a cash bill. Recorded only: it pays nothing.</summary>
        [JsonProperty("cash_bill")] public bool CashBill;
    }
    public class ConfirmGrnRequest
    {
        /// <summary>Set when the goods are paid for as they arrive: a payment of the net is recorded with the confirm.</summary>
        [JsonProperty("paid_now")] public PaidNow PaidNow;
        /// <summary>The bill waits for the cashier, who pays it in cash from the drawer. Not with paid_now.</summary>
        [JsonProperty("pay_at_cashier")] public bool PayAtCashier;
    }
    public class PaidNow
    {
        public string Method;                       // cash or cheque
        [JsonProperty("cheque_no")] public string ChequeNo;
        /// <summary>Left out it is today.</summary>
        [JsonProperty("cheque_date")] public string ChequeDate;
        /// <summary>Left out it is the supplier's cheque payee.</summary>
        public string Payee;
    }
    public class GrnLineRequest
    {
        [JsonProperty("item_id")] public int ItemId; [JsonProperty("batch_no")] public string BatchNo;
        [JsonProperty("expiry_date")] public string ExpiryDate;
        [JsonProperty("ordered_qty")] public int OrderedQty; [JsonProperty("received_qty")] public int ReceivedQty;
        [JsonProperty("free_qty")] public int FreeQty; [JsonProperty("unit_cost_cents")] public long UnitCostCents;
        [JsonProperty("selling_price_cents")] public long SellingPriceCents;
        [JsonProperty("wholesale_price_cents")] public long WholesalePriceCents;
        // received in packs: the service works out received_qty and unit_cost_cents from these, and free_packs add to free_qty
        public int? Packs; [JsonProperty("free_packs")] public int? FreePacks; [JsonProperty("pack_cost_cents")] public long? PackCostCents;
        /// <summary>Units in one supplier pack on this invoice; left out it is the item's pack size.</summary>
        [JsonProperty("pack_size")] public int? PackSize;
        /// <summary>Paid units beside the whole packs.</summary>
        [JsonProperty("loose_qty")] public int? LooseQty;
        [JsonProperty("discount_bps")] public int DiscountBps;
        /// <summary>Printed retail price (MRP), of one supplier pack or of one unit as <see cref="RetailPerUnit"/> says.</summary>
        [JsonProperty("retail_price_cents")] public long? RetailPriceCents;
        [JsonProperty("retail_per_unit")] public bool RetailPerUnit;
        [JsonProperty("supplier_code")] public string SupplierCode; [JsonProperty("supplier_name")] public string SupplierName;
        /// <summary>Lines with the same number are the batches of one priced invoice line.</summary>
        [JsonProperty("line_no")] public int? LineNo;
    }
    public class SupplierItem
    {
        [JsonProperty("item_id")] public int ItemId; public string Code;
        [JsonProperty("supplier_code")] public string SupplierCode; [JsonProperty("supplier_name")] public string SupplierName;
    }
    public class SupplierItemsDto { public List<SupplierItem> Items = new List<SupplierItem>(); }
    public class EarlierGrn { public int Id; [JsonProperty("invoice_date")] public string InvoiceDate; }
    public class EarlierGrnsDto { public List<EarlierGrn> Grns = new List<EarlierGrn>(); }

    // ── Supplier bills paid at the cashier ───────────────────────────────────
    public class CashierBill
    {
        [JsonProperty("grn_id")] public int GrnId;
        public string Supplier;
        [JsonProperty("invoice_no")] public string InvoiceNo;
        [JsonProperty("invoice_date")] public string InvoiceDate;
        [JsonProperty("due_cents")] public long DueCents;
    }
    public class CashierBillList { public List<CashierBill> Bills = new List<CashierBill>(); }
    public class CashierBillPayRequest
    {
        [JsonProperty("amount_cents")] public long AmountCents;
        /// <summary>The amount due as the cashier saw it; refused if it has changed since.</summary>
        [JsonProperty("due_cents")] public long DueCents;
        [JsonProperty("request_id")] public string RequestId;
    }

    // ── Shifts ───────────────────────────────────────────────────────────────
    public class OpenShiftRequest  { [JsonProperty("opening_cash_cents")] public long OpeningCashCents; public string Notes; }
    public class CloseShiftRequest { [JsonProperty("counted_cash_cents")] public long CountedCashCents; public string Notes; }

    // ── Settings ─────────────────────────────────────────────────────────────
    public class SettingDto { public string Key; public string Value; [JsonProperty("updated_at")] public string UpdatedAt; [JsonProperty("updated_by")] public int UpdatedBy; }
    public class UpdateSettingRequest { public string Value; }

    // ── Held sales, quotations, favourites ────────────────────────────────────
    public class HoldRow
    {
        public int Id; [JsonProperty("slip_no")] public string SlipNo; public string Name; [JsonProperty("expires_at")] public string ExpiresAt;
        [JsonProperty("created_by")] public string CreatedBy; public bool Wholesale; [JsonProperty("buyer_name")] public string BuyerName;
        [JsonProperty("total_cents")] public long TotalCents;
    }
    public class HoldListResponse { public List<HoldRow> Holds = new List<HoldRow>(); }

    public class CreateQuotationRequest
    {
        public List<QuotationLineRequest> Lines = new List<QuotationLineRequest>();
        public bool Wholesale; [JsonProperty("buyer_name")] public string BuyerName;
    }
    public class QuotationLineRequest { [JsonProperty("item_id")] public int ItemId; public int Qty; }
    public class QuotationLineDto : QuotationLineRequest
    {
        public string Name; [JsonProperty("unit_price_cents")] public long UnitPriceCents; [JsonProperty("line_total_cents")] public long LineTotalCents;
    }
    public class QuotationDto
    {
        public int Id; [JsonProperty("quote_no")] public string QuoteNo; [JsonProperty("created_at")] public string CreatedAt;
        [JsonProperty("valid_until")] public string ValidUntil; public bool Wholesale; [JsonProperty("buyer_name")] public string BuyerName;
        [JsonProperty("total_cents")] public long TotalCents; [JsonProperty("created_by")] public string CreatedBy;
        public List<QuotationLineDto> Lines = new List<QuotationLineDto>();
    }
    public class QuotationListResponse { public List<QuotationDto> Quotations = new List<QuotationDto>(); }
    public class FavouriteList { public List<ItemDto> Items = new List<ItemDto>(); }
    public class FavouritesRequest { [JsonProperty("item_ids")] public List<int> ItemIds; }

    // ── Error ─────────────────────────────────────────────────────────────────
    public class ErrorResponse { public string Error; public string Code; }

    // ── Reports ──────────────────────────────────────────────────────────────
    /// <summary>Confirmed goods received by invoice date, and what they add up to.</summary>
    public class PurchaseReportDto
    {
        public string From; public string To;
        public List<PurchaseRow> Rows = new List<PurchaseRow>();
        [JsonProperty("gross_cents")] public long GrossCents; [JsonProperty("discount_cents")] public long DiscountCents;
        [JsonProperty("vat_cents")] public long VatCents; [JsonProperty("net_cents")] public long NetCents;
    }
    public class PurchaseRow
    {
        [JsonProperty("grn_id")] public int GrnId; [JsonProperty("invoice_date")] public string InvoiceDate;
        [JsonProperty("invoice_no")] public string InvoiceNo; public string Supplier;
        [JsonProperty("gross_cents")] public long GrossCents; [JsonProperty("discount_cents")] public long DiscountCents;
        [JsonProperty("vat_cents")] public long VatCents; [JsonProperty("net_cents")] public long NetCents;
    }
    public class SalesReportDto
    {
        public string From; public string To; public string Group;
        public ReportTotals Totals = new ReportTotals();
        public List<ReportBucket> Series = new List<ReportBucket>();
        public List<ReportMethod> Methods = new List<ReportMethod>();
        /// <summary>The card figure of Methods broken down by card company.</summary>
        public List<CardTotal> Cards = new List<CardTotal>();
        public List<ReportStaff> Staff = new List<ReportStaff>();
        [JsonProperty("top_items")] public List<ReportItem> TopItems = new List<ReportItem>();
        [JsonProperty("top_profit_items")] public List<ReportItem> TopProfitItems = new List<ReportItem>();
    }
    public class ReportTotals
    {
        public int Bills; [JsonProperty("gross_cents")] public long GrossCents; [JsonProperty("discount_cents")] public long DiscountCents;
        [JsonProperty("net_cents")] public long NetCents; [JsonProperty("returns_cents")] public long ReturnsCents;
        [JsonProperty("average_cents")] public long AverageCents;
        public ProfitFigures Profit = new ProfitFigures();
    }
    public class ReportStaff : ReportTotals { [JsonProperty("user_id")] public int UserId; public string Name; }
    public class ReportBucket { public string Start; public int Bills; [JsonProperty("net_cents")] public long NetCents; public ProfitFigures Profit = new ProfitFigures(); }
    public class ReportMethod { public string Method; public int Bills; [JsonProperty("amount_cents")] public long AmountCents; }
    public class ReportItem { [JsonProperty("item_id")] public int ItemId; public string Name; public long Qty; [JsonProperty("sales_cents")] public long SalesCents; public ProfitFigures Profit = new ProfitFigures(); }
    public class StockReportDto
    {
        [JsonProperty("cost_cents")] public long CostCents; [JsonProperty("retail_cents")] public long RetailCents;
        [JsonProperty("expired_cost_cents")] public long ExpiredCostCents;
        [JsonProperty("damaged_qty")] public long DamagedQty; [JsonProperty("damaged_cost_cents")] public long DamagedCostCents;
        /// <summary>Unexpired units in stock that were paid for, and those that came free.</summary>
        [JsonProperty("paid_qty")] public long PaidQty; [JsonProperty("free_qty")] public long FreeQty;
        [JsonProperty("low_count")] public int LowCount; [JsonProperty("out_count")] public int OutCount;
        [JsonProperty("expiring_count")] public int ExpiringCount; [JsonProperty("expired_count")] public int ExpiredCount;
        public List<ReportExpiryMonth> Expiry = new List<ReportExpiryMonth>();
    }
    public class ReportExpiryMonth { public string Month; public int Batches; public long Qty; [JsonProperty("cost_cents")] public long CostCents; }

    // ── Medicine sales report ────────────────────────────────────────────────
    public class MedicineReportDto
    {
        public string From; public string To; public string Group;
        public int Days; public int Total; public int Limit; public int Offset;
        public MedicineTotals Totals = new MedicineTotals();
        public List<MedicineRow> Items = new List<MedicineRow>();
        public List<MedicineBucket> Series = new List<MedicineBucket>();
    }
    public class MedicineTotals
    {
        [JsonProperty("medicines_sold")] public int MedicinesSold; public long Qty; [JsonProperty("returned_qty")] public long ReturnedQty;
        [JsonProperty("net_cents")] public long NetCents; public int Bills;
        [JsonProperty("cost_cents")] public long CostCents; [JsonProperty("profit_cents")] public long ProfitCents;
        [JsonProperty("margin_bps")] public int? MarginBps;
    }
    public class MedicineRow
    {
        [JsonProperty("item_id")] public int ItemId; public string Code; public string Name; [JsonProperty("generic_name")] public string GenericName;
        public string Manufacturer; public long Qty; [JsonProperty("returned_qty")] public long ReturnedQty;
        [JsonProperty("net_cents")] public long NetCents; public int Bills; [JsonProperty("avg_per_day")] public decimal AveragePerDay;
        [JsonProperty("on_hand_qty")] public long OnHandQty; [JsonProperty("last_sold")] public string LastSold;
        [JsonProperty("cost_cents")] public long CostCents; [JsonProperty("profit_cents")] public long ProfitCents;
        [JsonProperty("margin_bps")] public int? MarginBps;
    }
    public class MedicineBucket { public string Start; public long Qty; [JsonProperty("net_cents")] public long NetCents; }
    public class MedicinePivotDto
    {
        public string From; public string To; public string Group; public int Total;
        public List<string> Columns = new List<string>();
        public List<MedicinePivotRow> Rows = new List<MedicinePivotRow>();
    }
    public class MedicinePivotRow { [JsonProperty("item_id")] public int ItemId; public string Code; public string Name; public long Total; public long[] Values; }
    public class MedicineFiltersDto
    {
        public List<string> Manufacturers = new List<string>();
        public List<SupplierChoice> Suppliers = new List<SupplierChoice>();
        public List<string> Racks = new List<string>();
    }
    public class SupplierChoice { public int Id; public string Name; }

    // ── Product edit ─────────────────────────────────────────────────────────
    public class ItemDetailDto
    {
        public int Id; public string Code; public string Name; [JsonProperty("generic_name")] public string GenericName;
        public string Manufacturer; [JsonProperty("rack_location")] public string RackLocation;
        [JsonProperty("unit_name")] public string UnitName; [JsonProperty("pack_size")] public int PackSize;
        [JsonProperty("min_stock")] public int MinStock; [JsonProperty("max_stock")] public int MaxStock;
        [JsonProperty("expiry_notice_days")] public int ExpiryNoticeDays;
        [JsonProperty("is_non_returnable")] public bool IsNonReturnable; public bool Active;
        [JsonProperty("is_schedule3")] public bool IsSchedule3;
        [JsonProperty("allowed_discount_bps")] public int AllowedDiscountBps;
        [JsonProperty("selling_price_cents")] public long SellingPriceCents;
        [JsonProperty("wholesale_price_cents")] public long WholesalePriceCents;
        [JsonProperty("cost_cents")] public long CostCents;
        public List<string> Barcodes = new List<string>();
    }
    /// <summary>A field left null is not changed. An empty barcode list removes them all.</summary>
    public class UpdateItemRequest
    {
        public string Name; [JsonProperty("generic_name")] public string GenericName;
        public string Manufacturer; [JsonProperty("rack_location")] public string RackLocation;
        [JsonProperty("unit_name")] public string UnitName; [JsonProperty("pack_size")] public int? PackSize;
        [JsonProperty("min_stock")] public int? MinStock; [JsonProperty("max_stock")] public int? MaxStock;
        [JsonProperty("expiry_notice_days")] public int? ExpiryNoticeDays;
        [JsonProperty("is_non_returnable")] public bool? IsNonReturnable; public bool? Active;
        [JsonProperty("is_schedule3")] public bool? IsSchedule3;
        [JsonProperty("allowed_discount_bps")] public int? AllowedDiscountBps;
        [JsonProperty("selling_price_cents")] public long? SellingPriceCents;
        [JsonProperty("wholesale_price_cents")] public long? WholesalePriceCents;
        [JsonProperty("cost_cents")] public long? CostCents;
        public List<string> Barcodes;
    }

    // ── Stock adjustment ─────────────────────────────────────────────────────
    public class StockAdjustmentRequest { public List<StockAdjustmentLine> Lines = new List<StockAdjustmentLine>(); }
    /// <summary>Give the counted quantity or the change, not both.</summary>
    public class StockAdjustmentLine
    {
        [JsonProperty("batch_id")] public int BatchId;
        [JsonProperty("counted_qty")] public int? CountedQty;
        [JsonProperty("qty_change")] public int? QtyChange;
        /// <summary>What the screen showed; the line is refused if the batch has changed since.</summary>
        [JsonProperty("expected_qty")] public int? ExpectedQty;
        public string Reason; public string Note;
        /// <summary>Write off from the damaged figure: the quantities above are then damaged units.</summary>
        [JsonProperty("from_damaged")] public bool FromDamaged;
    }
    /// <summary>Free units a rep or supplier gives for expired products, without an invoice.</summary>
    public class FreeStockRequest
    {
        [JsonProperty("item_id")] public int ItemId; [JsonProperty("batch_no")] public string BatchNo;
        [JsonProperty("expiry_date")] public string ExpiryDate; public int Qty;
        [JsonProperty("supplier_id")] public int SupplierId; [JsonProperty("rep_name")] public string RepName;
        [JsonProperty("replaces_batch_id")] public int? ReplacesBatchId; public string Note;
    }
    public class StockAdjustmentRow
    {
        public int Id; [JsonProperty("item_id")] public int ItemId; public string Code; public string Name;
        [JsonProperty("batch_id")] public int BatchId; [JsonProperty("batch_no")] public string BatchNo;
        [JsonProperty("expiry_date")] public string ExpiryDate;
        [JsonProperty("qty_before")] public int QtyBefore; [JsonProperty("qty_after")] public int QtyAfter;
        [JsonProperty("qty_change")] public int QtyChange; public string Reason; public string Note;
        public string User; [JsonProperty("adjusted_at")] public string AdjustedAt;
        [JsonProperty("damaged_change")] public int DamagedChange;
    }
    public class StockAdjustmentList { public List<StockAdjustmentRow> Adjustments = new List<StockAdjustmentRow>(); }

    // ── Supplier dues, payments and returns ──────────────────────────────────
    public class SupplierAccount
    {
        public int Id; public string Name; public string Phone; public string Address; [JsonProperty("credit_days")] public int CreditDays;
        [JsonProperty("cheque_payee")] public string ChequePayee;
        [JsonProperty("outstanding_cents")] public long OutstandingCents; [JsonProperty("overdue_cents")] public long OverdueCents;
        [JsonProperty("due_week_cents")] public long DueWeekCents;
        [JsonProperty("credit_limit_cents")] public long CreditLimitCents;
        [JsonIgnore] public bool OverLimit => CreditLimitCents > 0 && OutstandingCents > CreditLimitCents;
        public override string ToString() => Name;
    }
    public class SupplierAccountsDto { public List<SupplierAccount> Suppliers = new List<SupplierAccount>(); }
    public class StatementEntry
    {
        public string Date; public string Type; public int Id; public string Number; public string Details;
        [JsonProperty("charge_cents")] public long ChargeCents; [JsonProperty("credit_cents")] public long? CreditCents;
        [JsonProperty("balance_cents")] public long? BalanceCents;
        /// <summary>VAT inside the charge of a goods received entry.</summary>
        [JsonProperty("vat_cents")] public long VatCents;
    }
    public class SupplierInvoice
    {
        [JsonProperty("grn_id")] public int GrnId; [JsonProperty("invoice_no")] public string InvoiceNo;
        [JsonProperty("invoice_date")] public string InvoiceDate; [JsonProperty("due_date")] public string DueDate;
        [JsonProperty("total_cents")] public long TotalCents; [JsonProperty("paid_cents")] public long PaidCents;
        [JsonProperty("open_cents")] public long OpenCents;
    }
    public class SupplierStatementDto
    {
        public SupplierAccount Supplier;
        public List<StatementEntry> Entries = new List<StatementEntry>();
        public List<SupplierInvoice> Invoices = new List<SupplierInvoice>();
        /// <summary>Payments and return credits not set against a particular invoice.</summary>
        [JsonProperty("unallocated_cents")] public long? UnallocatedCents;
    }
    public class SupplierPaymentRequest
    {
        [JsonProperty("supplier_id")] public int SupplierId; [JsonProperty("amount_cents")] public long AmountCents; public string Method;
        [JsonProperty("cheque_no")] public string ChequeNo; [JsonProperty("cheque_date")] public string ChequeDate;
        public string Reference; public string Note;
        /// <summary>Who a cheque is made out to; left out it is the supplier's cheque payee.</summary>
        public string Payee;
        public List<PaymentAllocation> Allocations = new List<PaymentAllocation>();
        /// <summary>A GUID made by the screen: sent again, it records nothing more.</summary>
        [JsonProperty("request_id")] public string RequestId;
    }
    public class PaymentAllocation { [JsonProperty("grn_id")] public int GrnId; [JsonProperty("amount_cents")] public long AmountCents; }
    public class ReturnableBatch
    {
        [JsonProperty("batch_id")] public int BatchId; public string Name; [JsonProperty("batch_no")] public string BatchNo;
        [JsonProperty("expiry_date")] public string ExpiryDate; public int Remaining; public int Reserved;
        public int Damaged;
        /// <summary>Free units among Remaining and Damaged; paid ones go back first and only they are credited.</summary>
        public int Free; [JsonProperty("damaged_free")] public int DamagedFree;
        /// <summary>Null for staff who do not see cost, as are the prices and total on a return note.</summary>
        [JsonProperty("cost_cents")] public long? CostCents;
    }
    public class ReturnableDto { public List<ReturnableBatch> Batches = new List<ReturnableBatch>(); }
    public class SupplierReturnRequest
    {
        [JsonProperty("supplier_id")] public int SupplierId; public string Reason; public string Note;
        public List<SupplierReturnLine> Lines = new List<SupplierReturnLine>();
    }
    public class SupplierReturnLine { [JsonProperty("batch_id")] public int BatchId; public int Qty; [JsonProperty("from_damaged")] public bool FromDamaged; }
    public class SupplierReturnDto
    {
        public int Id; [JsonProperty("sr_no")] public string SrNo; public string Supplier; public string Reason; public string Note;
        [JsonProperty("issued_at")] public string IssuedAt; [JsonProperty("issued_by")] public string IssuedBy;
        [JsonProperty("total_cents")] public long? TotalCents;
        public List<SupplierReturnItem> Lines = new List<SupplierReturnItem>();
    }
    public class SupplierReturnItem
    {
        public string Name; [JsonProperty("batch_no")] public string BatchNo; [JsonProperty("expiry_date")] public string ExpiryDate;
        public int Qty; [JsonProperty("unit_cost_cents")] public long? UnitCostCents;
        [JsonProperty("from_damaged")] public bool FromDamaged;
        [JsonProperty("free_qty")] public int FreeQty;
    }

    // ── Print log ────────────────────────────────────────────────────────────
    public class PrintLogRequest
    {
        public string Kind;                 // label, grn, quotation, supplier_return, purchase_order or day_summary
        public string Reference;            // the document's number, or the date of a day summary; not for labels
        [JsonProperty("item_id")] public int ItemId;            // a label from the product list
        [JsonProperty("bill_line_id")] public int BillLineId;   // a label for a medicine on a bill
        public string Medicine;             // a label typed without choosing a product
    }

    // ── Profit (owner only) ──────────────────────────────────────────────────
    /// <summary>Sales here leave cancelled bills out and have discounts and refunds taken off.</summary>
    public class ProfitFigures
    {
        [JsonProperty("sales_cents")] public long SalesCents; [JsonProperty("cost_cents")] public long CostCents;
        [JsonProperty("profit_cents")] public long ProfitCents; [JsonProperty("margin_bps")] public int? MarginBps;
    }
}
