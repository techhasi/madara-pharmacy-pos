using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>Up to 12 items the owner puts on quick buttons on the Sale screen; the same for every counter.</summary>
    public static class FavouriteHandler
    {
        public const int Most = 12;

        // ── GET /api/v1/favourites ───────────────────────────────────────────
        public static object List(RequestContext rc)
        {
            rc.Auth("assistant", "preparer", "cashier", "owner");
            using (var conn = Db.Open())
            {
                var ids = conn.Rows(@"SELECT f.item_id FROM favourite_keys f JOIN items i ON i.id=f.item_id
                                      WHERE f.user_id IS NULL AND i.active=1 ORDER BY f.position", r => r.Int(0));
                return new FavouriteList { Items = ids.Select(id => ItemHandler.ById(conn, id)).ToList() };
            }
        }

        // ── PUT /api/v1/favourites ───────────────────────────────────────────
        public static object Put(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<FavouritesRequest>();
            var ids = req.ItemIds ?? throw new HttpException(400, "item_ids required");
            if (ids.Count > Most) throw new HttpException(422, $"at most {Most} favourite items");
            if (ids.Distinct().Count() != ids.Count) throw new HttpException(400, "an item is listed twice");
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    conn.Exec("DELETE FROM favourite_keys WHERE user_id IS NULL");
                    for (int i = 0; i < ids.Count; i++)
                    {
                        string name = conn.Text("SELECT name FROM items WHERE id=@id AND active=1", ("@id", ids[i]))
                                      ?? throw new HttpException(422, "item not found or inactive");
                        conn.Exec("INSERT INTO favourite_keys(position,item_id,label) VALUES(@p,@i,@l)",
                            ("@p", i), ("@i", ids[i]), ("@l", name));
                    }
                    Audit.Write(conn, info.UserId, "favourites_put", "favourite_keys", after: new { item_ids = ids });
                });
                return new { item_ids = ids };
            }
        }
    }
}
