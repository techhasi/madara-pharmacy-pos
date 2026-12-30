using System.Data.SQLite;

namespace Madara.Service
{
    /// <summary>
    /// The owner and the staff the owner has chosen: they edit products, adjust stock and see cost prices.
    /// Read from the database on each use, so a change in Users takes effect at once.
    /// </summary>
    public static class StockAccess
    {
        public static bool Allowed(SQLiteConnection conn, int userId, string role)
            => role == "owner" || conn.Long("SELECT can_manage_stock FROM users WHERE id=@id AND active=1", ("@id", userId)) == 1;

        public static void Demand(SQLiteConnection conn, TokenInfo user)
        {
            if (!Allowed(conn, user.UserId, user.Role)) throw new HttpException(403, "forbidden");
        }
    }
}
