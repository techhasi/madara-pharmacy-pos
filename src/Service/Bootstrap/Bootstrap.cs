using System;

namespace Madara.Service
{
    /// <summary>One-shot setup: creates the first owner. Usage: MadaraService --bootstrap username pin</summary>
    public static class Bootstrap
    {
        public static void Run(string[] args)
        {
            if (args.Length < 3)
            {
                Console.WriteLine("Usage: MadaraService --bootstrap <username> <pin>");
                Environment.Exit(1);
            }
            string username = args[1], pin = args[2];
            if (!Credentials.IsValidPin(pin))
            {
                Console.WriteLine("PIN must be 4-6 digits.");
                Environment.Exit(1);
            }

            ServiceHost.OpenData(ServiceHost.DefaultDataDir);
            using (var conn = Db.Open())
            {
                if (conn.Long("SELECT COUNT(*) FROM users WHERE role='owner'") > 0)
                {
                    Console.WriteLine("An owner already exists. Change PINs in the back office.");
                    return;
                }
                long id = conn.Insert("INSERT INTO users(username,display_name,pin_hash,role,active) VALUES(@u,@u,@h,'owner',1)",
                    ("@u", username), ("@h", Credentials.Hash(pin)));
                OwnerKeys.Current.Refresh(conn, (int)id, pin, conn.Text("SELECT pin_hash FROM users WHERE id=@id", ("@id", id)));
                Audit.Write(conn, null, "user_create", "user", id, after: new { username, role = "owner" });
                Console.WriteLine($"Owner user '{username}' created.");
            }
        }
    }
}
