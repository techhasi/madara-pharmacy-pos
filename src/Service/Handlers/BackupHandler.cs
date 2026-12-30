using System.Linq;

namespace Madara.Service.Handlers
{
    public static class BackupHandler
    {
        // any signed-in user on the main PC can see the result, so a failure is noticed
        public static object Status(RequestContext rc)
        {
            rc.Auth();
            var s = Backup.Current.ReadStatus();
            // no paths or error texts here: those are for the owner, in backup/run and the daily summary
            var targets = s.Targets?.ToDictionary(t => t.Key, t => new { state = t.Value.State, last_success = t.Value.LastSuccess });
            return new { state = s.State, last_run = s.LastRun, uploaded = s.Uploaded, warning = s.Warning, targets };
        }

        public static object Run(RequestContext rc)
        {
            rc.Auth("owner");
            return Backup.Current.Run();
        }
    }
}
