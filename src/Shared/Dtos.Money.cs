using System.Collections.Generic;
using Newtonsoft.Json;

namespace Madara.Shared
{
    // WP-C: profit and loss, exceptions, cheques and banking. Money is integer cents.

    public class ProfitLossDto
    {
        [JsonProperty("from")] public string From; [JsonProperty("to")] public string To;
        [JsonProperty("total_sales_cents")] public long TotalSalesCents;
        [JsonProperty("returns_cents")] public long ReturnsCents;
        [JsonProperty("net_sales_cents")] public long NetSalesCents;
        [JsonProperty("cost_cents")] public long CostCents;
        [JsonProperty("returned_cost_cents")] public long ReturnedCostCents;
        [JsonProperty("gross_profit_cents")] public long GrossProfitCents;
        [JsonProperty("expenses")] public List<ExpenseLine> Expenses = new List<ExpenseLine>();
        [JsonProperty("expenses_cents")] public long ExpensesCents;
        [JsonProperty("net_profit_cents")] public long NetProfitCents;
    }

    public class ExpenseLine
    {
        [JsonProperty("reason")] public string Reason; [JsonProperty("amount_cents")] public long AmountCents;
    }

    public class ExceptionReportDto
    {
        [JsonProperty("from")] public string From; [JsonProperty("to")] public string To;
        [JsonProperty("rows")] public List<ExceptionRow> Rows = new List<ExceptionRow>();
    }

    public class ExceptionRow
    {
        /// <summary>UTC, as stored.</summary>
        [JsonProperty("at")] public string At;
        [JsonProperty("type")] public string Type;
        [JsonProperty("label")] public string Label;
        [JsonProperty("user_id")] public int? UserId;
        [JsonProperty("user")] public string User;
        [JsonProperty("reference")] public string Reference;
        [JsonProperty("details")] public string Details;
        [JsonProperty("amount_cents")] public long? AmountCents;
    }

    public class ChequeDto
    {
        [JsonProperty("id")] public int Id;
        [JsonProperty("direction")] public string Direction;
        [JsonProperty("source_type")] public string SourceType;
        [JsonProperty("party")] public string Party;
        [JsonProperty("cheque_no")] public string ChequeNo;
        [JsonProperty("bank")] public string Bank;
        [JsonProperty("due_date")] public string DueDate;
        [JsonProperty("amount_cents")] public long AmountCents;
        [JsonProperty("status")] public string Status;
        /// <summary>The date of the present status; null while pending.</summary>
        [JsonProperty("status_date")] public string StatusDate;
        [JsonProperty("status_by")] public string StatusBy;
        [JsonProperty("details")] public string Details;
        /// <summary>Taken on a bill that was later cancelled: not counted and not to be deposited.</summary>
        [JsonProperty("bill_cancelled")] public bool BillCancelled;
    }

    public class ChequeListDto
    {
        [JsonProperty("cheques")] public List<ChequeDto> Cheques = new List<ChequeDto>();
        // open cheques (pending or deposited) among all those that pass the filters, not only this page
        [JsonProperty("received_cents")] public long ReceivedCents;
        [JsonProperty("given_cents")] public long GivenCents;
        /// <summary>How many pass the filters; <see cref="Cheques"/> holds one page of them when a limit was asked for.</summary>
        [JsonProperty("total")] public int Total;
        [JsonProperty("offset")] public int Offset;
        /// <summary>Pending or deposited among all that pass the filters; they come first in the list.</summary>
        [JsonProperty("open")] public int Open;
    }

    /// <summary>A received cheque entered by hand.</summary>
    public class ChequeRequest
    {
        [JsonProperty("party")] public string Party; [JsonProperty("cheque_no")] public string ChequeNo;
        [JsonProperty("bank")] public string Bank; [JsonProperty("due_date")] public string DueDate;
        [JsonProperty("amount_cents")] public long AmountCents; [JsonProperty("note")] public string Note;
    }

    public class ChequeStatusRequest
    {
        [JsonProperty("status")] public string Status;
        /// <summary>yyyy-MM-dd; today when empty.</summary>
        [JsonProperty("date")] public string Date;
        [JsonProperty("note")] public string Note;
        /// <summary>Needed to mark a received cheque deposited.</summary>
        [JsonProperty("account_id")] public int? AccountId;
    }

    public class BankAccountDto
    {
        [JsonProperty("id")] public int Id;
        [JsonProperty("bank")] public string Bank; [JsonProperty("branch")] public string Branch;
        [JsonProperty("account_name")] public string AccountName; [JsonProperty("account_no")] public string AccountNo;
        [JsonProperty("deposited_cents")] public long DepositedCents;
        public override string ToString() => $"{Bank} - {AccountNo}";
    }

    public class BankAccountsDto
    {
        [JsonProperty("accounts")] public List<BankAccountDto> Accounts = new List<BankAccountDto>();
    }

    public class BankDepositRequest
    {
        [JsonProperty("account_id")] public int AccountId;
        [JsonProperty("date")] public string Date;
        /// <summary>cash or cheque.</summary>
        [JsonProperty("method")] public string Method;
        /// <summary>For cash; a cheque deposit is what its cheques add up to.</summary>
        [JsonProperty("amount_cents")] public long AmountCents;
        [JsonProperty("cheque_ids")] public List<int> ChequeIds;
        [JsonProperty("slip_no")] public string SlipNo;
        [JsonProperty("note")] public string Note;
    }

    public class BankDepositDto
    {
        [JsonProperty("id")] public int Id;
        [JsonProperty("date")] public string Date;
        [JsonProperty("account")] public string Account;
        [JsonProperty("method")] public string Method;
        [JsonProperty("amount_cents")] public long AmountCents;
        [JsonProperty("cheques")] public int Cheques;
        [JsonProperty("reversed")] public bool Reversed;
        [JsonProperty("slip_no")] public string SlipNo;
        [JsonProperty("note")] public string Note;
        [JsonProperty("by")] public string By;
    }

    public class BankDepositsDto
    {
        [JsonProperty("deposits")] public List<BankDepositDto> Deposits = new List<BankDepositDto>();
    }
}
