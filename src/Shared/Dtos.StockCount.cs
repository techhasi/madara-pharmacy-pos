using System.Collections.Generic;
using Newtonsoft.Json;

namespace Madara.Shared
{
    public class CreateStockCountRequest { public string Name; public string Scope; public string Rack; [JsonProperty("supplier_id")] public int? SupplierId; }

    public class StockCountDto
    {
        public int Id; public string Name; public string Scope; public string Rack;
        [JsonProperty("supplier_id")] public int? SupplierId;
        [JsonProperty("supplier_name")] public string SupplierName;
        public string Status;
        [JsonProperty("created_by")] public string CreatedBy;
        [JsonProperty("created_at")] public string CreatedAt;
        [JsonProperty("closed_at")] public string ClosedAt;
        public int Counted;
    }

    public class StockCountList { public List<StockCountDto> Counts = new List<StockCountDto>(); [JsonProperty("can_post")] public bool CanPost; }

    public class CountSupplier { public int Id; public string Name; }
    public class StockCountOptions { public List<string> Racks = new List<string>(); public List<CountSupplier> Suppliers = new List<CountSupplier>(); }

    /// <summary>A batch to count. It carries no system quantity: that stays hidden while counting.</summary>
    public class CountBatch
    {
        [JsonProperty("batch_id")] public int BatchId;
        public string Code; public string Name; public string Rack;
        [JsonProperty("batch_no")] public string BatchNo;
        [JsonProperty("expiry_date")] public string ExpiryDate;
        [JsonProperty("counted_qty")] public int? CountedQty;
        /// <summary>Already posted; it cannot be counted again in this count.</summary>
        public bool Posted;
        /// <summary>Stamp of the batch's stock when it was listed; sent back with the figure.</summary>
        public string Seen;
    }

    public class CountBatchList { public int Total; public List<CountBatch> Batches = new List<CountBatch>(); }

    /// <summary>A counted batch, or a note about stock found that is not in the system (no batch).</summary>
    public class StockCountLine : CountBatch
    {
        [JsonProperty("line_id")] public int LineId;
        public string Note;
        [JsonProperty("counted_by")] public string CountedBy;
        // the rest is filled only for a review by someone who may post
        public int? Expected;
        public int? Difference;
        public int Held;
        [JsonProperty("sold_during_count")] public bool SoldDuringCount;
    }

    public class StockCountDetail
    {
        public StockCountDto Count;
        public List<StockCountLine> Lines = new List<StockCountLine>();
        /// <summary>Batches with stock in the count's scope that nobody has counted.</summary>
        public int Uncounted;
        [JsonProperty("can_post")] public bool CanPost;
        /// <summary>Given with a review; posting sends it back.</summary>
        public string Revision;
    }

    /// <summary>
    /// batch_id counts a batch; without it, note records stock that is not in the system. A counted_qty of null takes
    /// the figure (batch_id) or the note (line_id) out again.
    /// </summary>
    public class CountEntry
    {
        [JsonProperty("batch_id")] public int? BatchId;
        [JsonProperty("line_id")] public int? LineId;
        public string Note;
        [JsonProperty("counted_qty")] public int? CountedQty;
        public string Seen;
    }

    public class PostStockCountRequest { public string Revision; }

    public class CountEntriesRequest { public List<CountEntry> Lines = new List<CountEntry>(); }

    public class CountRefusal
    {
        [JsonProperty("batch_id")] public int BatchId;
        public string Name;
        [JsonProperty("batch_no")] public string BatchNo;
        public string Reason;
    }

    public class StockCountPostResult
    {
        public string Status;
        public int Posted;
        public int Unchanged;
        public int Noted;
        public List<CountRefusal> Refused = new List<CountRefusal>();
    }
}
