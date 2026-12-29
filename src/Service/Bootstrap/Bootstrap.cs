using System;
using System.IO;
using System.Data.SQLite;
using BCrypt.Net;

/// <summary>
/// One-shot bootstrap: creates the initial owner user if none exists.
/// Usage: MadaraService --bootstrap username pin
/// Called from Program.cs when --bootstrap args are present.
/// </summary>
namespace Madara.Service
{
    public static class Bootstrap
    {
        public static void Run(string[] args)
        {
            if (args.Length < 3 || args[0] != "--bootstrap")
            {
                Console.WriteLine("Usage: MadaraService --bootstrap <username> <pin>");
                Environment.Exit(1);
            }
            string username = args[1];
            string pin      = args[2];
            if (pin.Length < 4 || pin.Length > 6)
            {
                Console.WriteLine("PIN must be 4-6 digits.");
                Environment.Exit(1);
            }

            string dataDir = Environment.GetEnvironmentVariable("MADARA_DATA")
                          ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MadaraPOS");
            Directory.CreateDirectory(dataDir);
            string dbPath  = Path.Combine(dataDir, "madara.db");
            string keyFile = Path.Combine(dataDir, "data.key");

            Crypto.InitOrGenerate(keyFile);
            Db.Init(dbPath);

            using (var conn = Db.Open())
            {
                using (var check = conn.CreateCommand())
                {
                    check.CommandText = "SELECT COUNT(*) FROM users WHERE role='owner'";
                    long owners = (long)check.ExecuteScalar();
                    if (owners > 0)
                    {
                        Console.WriteLine($"An owner already exists. Use PATCH /users/{{id}} to change PIN.");
                        return;
                    }
                }
                string hash = BCrypt.Net.BCrypt.HashPassword(pin, workFactor: 12);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"INSERT INTO users(username,display_name,pin_hash,role,active)
                                        VALUES(@u,@d,@h,'owner',1)";
                    cmd.Parameters.Add(new SQLiteParameter("@u", username));
                    cmd.Parameters.Add(new SQLiteParameter("@d", username));
                    cmd.Parameters.Add(new SQLiteParameter("@h", hash));
                    cmd.ExecuteNonQuery();
                }
                Console.WriteLine($"Owner user '{username}' created.");
            }
        }
    }
}
