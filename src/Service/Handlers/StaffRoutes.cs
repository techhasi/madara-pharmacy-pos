namespace Madara.Service.Handlers
{
    /// <summary>WP-E routes: messages, attendance, targets and commission, insurance claims, non-moving items.</summary>
    internal static class StaffRoutes
    {
        internal static void Register(Router r)
        {
            r.Add("GET", "/api/v1/sms", SmsHandler.Get);
            r.Add("PUT", "/api/v1/sms", SmsHandler.Put);
            r.Add("POST", "/api/v1/sms/test", SmsHandler.TestConnection);
            r.Add("POST", "/api/v1/sms/test-send", SmsHandler.TestSend);
            r.Add("POST", "/api/v1/sms/held/send", SmsHandler.SendHeld);
            r.Add("POST", "/api/v1/sms/held/discard", SmsHandler.DiscardHeld);
            r.Add("GET", "/api/v1/messages", MessageHandler.List);
            r.Add("POST", "/api/v1/messages", MessageHandler.Create, 201);
            r.Add("POST", @"/api/v1/messages/(?<id>\d+)/cancel", MessageHandler.Cancel);
            r.Add("POST", @"/api/v1/messages/(?<id>\d+)/retry", MessageHandler.Retry);
            r.Add("GET", "/api/v1/reports/closing-message", MessageHandler.Closing);
            r.Add("POST", "/api/v1/reports/closing-message/send", MessageHandler.SendClosing, 201);

            r.Add("GET", "/api/v1/attendance", AttendanceHandler.List);
            r.Add("POST", "/api/v1/attendance/clock-out", AttendanceHandler.ClockOut);
            r.Add("PUT", @"/api/v1/attendance/(?<id>\d+)", AttendanceHandler.Correct);
            r.Add("POST", @"/api/v1/attendance/(?<id>\d+)/delete", AttendanceHandler.Delete);

            r.Add("GET", "/api/v1/targets", TargetHandler.Targets);
            r.Add("PUT", "/api/v1/targets", TargetHandler.PutTarget);
            r.Add("GET", "/api/v1/commission", TargetHandler.Commission);
            r.Add("PUT", "/api/v1/commission/rates", TargetHandler.PutRate);
            r.Add("GET", "/api/v1/reports/non-moving", NonMovingReport.Get);

            r.Add("GET", "/api/v1/insurers", ClaimHandler.Insurers);
            r.Add("POST", "/api/v1/insurers", ClaimHandler.AddInsurer, 201);
            r.Add("PUT", @"/api/v1/insurers/(?<id>\d+)", ClaimHandler.UpdateInsurer);
            r.Add("GET", "/api/v1/claims", ClaimHandler.Find);
            r.Add("POST", "/api/v1/claims", ClaimHandler.Create, 201);
            r.Add("GET", @"/api/v1/claims/(?<id>\d+)", ClaimHandler.Get);
            r.Add("POST", @"/api/v1/claims/(?<id>\d+)/print", ClaimHandler.Print);
            r.Add("POST", @"/api/v1/claims/(?<id>\d+)/delete", ClaimHandler.Delete);
        }
    }
}
