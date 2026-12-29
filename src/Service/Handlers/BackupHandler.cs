namespace Madara.Service.Handlers
{
    public static class BackupHandler
    {
        // any signed-in user on the main PC can see the result, so a failure is noticed
        public static object Status(RequestContext rc)
        {
            rc.Auth();
            var s = Backup.Current.ReadStatus();
            return new { state = s.State, last_run = s.LastRun, uploaded = s.Uploaded };
        }

        public static object Run(RequestContext rc)
        {
            rc.Auth("owner");
            return Backup.Current.Run();
        }
    }
}
