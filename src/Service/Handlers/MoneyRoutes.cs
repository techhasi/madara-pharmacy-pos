namespace Madara.Service.Handlers
{
    /// <summary>WP-C: profit and loss, exceptions, cheques and banking. All owner only.</summary>
    internal static class MoneyRoutes
    {
        internal static void Register(Router r)
        {
            r.Add("GET", "/api/v1/reports/profit-loss", ProfitLossHandler.Get);
            r.Add("GET", "/api/v1/reports/exceptions", ExceptionReport.Get);
            r.Add("GET", "/api/v1/cheques", ChequeHandler.List);
            r.Add("POST", "/api/v1/cheques", ChequeHandler.Create, 201);
            r.Add("POST", @"/api/v1/cheques/(?<id>\d+)/status", ChequeHandler.SetStatus);
            r.Add("GET", "/api/v1/bank-accounts", ChequeHandler.Accounts);
            r.Add("POST", "/api/v1/bank-accounts", ChequeHandler.CreateAccount, 201);
            r.Add("POST", @"/api/v1/bank-accounts/(?<id>\d+)/deactivate", ChequeHandler.DeactivateAccount);
            r.Add("POST", @"/api/v1/supplier-payments/(?<id>\d+)/reverse", ReversalHandler.SupplierPayment);
            r.Add("POST", @"/api/v1/customer-payments/(?<id>\d+)/reverse", ReversalHandler.CustomerPayment);
            r.Add("POST", @"/api/v1/bank-deposits/(?<id>\d+)/reverse", ReversalHandler.Deposit);
            r.Add("POST", @"/api/v1/cheques/(?<id>\d+)/reverse", ReversalHandler.Cheque);
            r.Add("GET", "/api/v1/bank-deposits", ChequeHandler.Deposits);
            r.Add("POST", "/api/v1/bank-deposits", ChequeHandler.Deposit, 201);
        }
    }
}
