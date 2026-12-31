using System.Collections.Generic;
using Newtonsoft.Json;

// WP-B: purchase orders, reorder suggestions, bulk prices and price comparison
namespace Madara.Shared
{
    public partial class CreateGrnRequest
    {
        /// <summary>The purchase order these goods answer; confirming adds what arrived to its lines.</summary>
        [JsonProperty("purchase_order_id")] public int? PurchaseOrderId;
    }

    public class PurchaseOrderRequest
    {
        [JsonProperty("supplier_id")] public int SupplierId;
        public string Note;
        public List<PurchaseOrderRequestLine> Lines = new List<PurchaseOrderRequestLine>();
        /// <summary>Add the quantities to the supplier's draft order when there is one, instead of making another.</summary>
        [JsonProperty("append_to_draft")] public bool AppendToDraft;
    }

    public class PurchaseOrderRequestLine { [JsonProperty("item_id")] public int ItemId; public int Qty; }

    public class PurchaseOrderDto
    {
        public int Id; [JsonProperty("po_no")] public string PoNo;
        [JsonProperty("supplier_id")] public int SupplierId; public string Supplier;
        /// <summary>draft, sent, part_received, received, cancelled or closed.</summary>
        public string Status;
        public string Note;
        [JsonProperty("created_at")] public string CreatedAt; [JsonProperty("created_by")] public string CreatedBy;
        [JsonProperty("sent_at")] public string SentAt;
        /// <summary>At the last cost: an estimate only.</summary>
        [JsonProperty("total_cents")] public long TotalCents;
        [JsonProperty("line_count")] public int LineCount;
        public List<PurchaseOrderLineDto> Lines = new List<PurchaseOrderLineDto>();
    }

    public class PurchaseOrderLineDto
    {
        [JsonProperty("item_id")] public int ItemId; public string Code; public string Name;
        [JsonProperty("unit_name")] public string UnitName; [JsonProperty("pack_size")] public int PackSize;
        public int Qty; [JsonProperty("received_qty")] public int ReceivedQty;
        [JsonProperty("unit_cost_cents")] public long UnitCostCents; [JsonProperty("amount_cents")] public long AmountCents;
        public int Outstanding => Qty > ReceivedQty ? Qty - ReceivedQty : 0;
    }

    public class PurchaseOrderList { public List<PurchaseOrderDto> Orders = new List<PurchaseOrderDto>(); }

    public class ReorderList
    {
        [JsonProperty("sales_days")] public int SalesDays; [JsonProperty("cover_days")] public int CoverDays;
        public List<ReorderRow> Items = new List<ReorderRow>();
    }

    public class ReorderRow
    {
        [JsonProperty("item_id")] public int ItemId; public string Code; public string Name;
        [JsonProperty("supplier_id")] public int? SupplierId; public string Supplier;
        [JsonProperty("sold_qty")] public long SoldQty; [JsonProperty("on_hand")] public long OnHand; [JsonProperty("on_order")] public long OnOrder;
        [JsonProperty("min_stock")] public int MinStock; [JsonProperty("max_stock")] public int MaxStock;
        [JsonProperty("need_qty")] public long NeedQty; [JsonProperty("pack_size")] public int PackSize;
        public long Packs; [JsonProperty("order_qty")] public long OrderQty;
        [JsonProperty("unit_cost_cents")] public long? UnitCostCents; [JsonProperty("amount_cents")] public long? AmountCents;
    }

    public class BulkPriceRequest
    {
        [JsonProperty("supplier_id")] public int? SupplierId;
        public string Manufacturer;
        [JsonProperty("category_id")] public int? CategoryId;
        public string Q;
        public bool All;
        /// <summary>percent: change the price by selling_bps. margin: latest cost plus selling_bps.</summary>
        public string Mode;
        [JsonProperty("selling_bps")] public int SellingBps;
        /// <summary>Left out the wholesale price stays.</summary>
        [JsonProperty("wholesale_bps")] public int? WholesaleBps;
        /// <summary>Round the new price up to 100, 500 or 1000 cents; 0 = to the cent.</summary>
        [JsonProperty("round_to_cents")] public int RoundToCents;
        /// <summary>From the preview, so that only what was seen is applied.</summary>
        public string Token;
    }

    public class BulkPriceRow
    {
        [JsonProperty("item_id")] public int ItemId; public string Code; public string Name;
        [JsonProperty("cost_cents")] public long CostCents;
        [JsonProperty("old_selling_cents")] public long OldSellingCents; [JsonProperty("new_selling_cents")] public long NewSellingCents;
        [JsonProperty("old_wholesale_cents")] public long OldWholesaleCents; [JsonProperty("new_wholesale_cents")] public long NewWholesaleCents;
        /// <summary>One unit at the last printed retail, when goods received recorded one.</summary>
        [JsonProperty("retail_cents")] public long? RetailCents;
        [JsonProperty("below_cost")] public bool BelowCost; [JsonProperty("off_retail")] public bool OffRetail;
    }

    public class BulkPricePreview
    {
        public List<BulkPriceRow> Rows = new List<BulkPriceRow>();
        public string Token;
        /// <summary>Matching items left out: no cost to work a margin from, or a price that would become nothing.</summary>
        public int Skipped;
    }

    public class BulkPriceResult { public int Changed; }

    public class NamedId { public int Id; public string Name; public override string ToString() => Name; }

    public class BulkFilters
    {
        public List<NamedId> Suppliers = new List<NamedId>(), Categories = new List<NamedId>();
        public List<string> Manufacturers = new List<string>();
    }

    public class PriceComparison
    {
        [JsonProperty("total_items")] public int TotalItems;
        public List<PriceComparisonRow> Rows = new List<PriceComparisonRow>();
    }

    public class PriceComparisonRow
    {
        [JsonProperty("item_id")] public int ItemId; public string Code; public string Name; public string Supplier;
        [JsonProperty("cost_cents")] public long CostCents; public string Date;
        [JsonProperty("selling_cents")] public long SellingCents; [JsonProperty("margin_bps")] public long MarginBps;
        public bool Cheapest;
    }
}
