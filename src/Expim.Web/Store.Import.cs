using Expim.Web.Marketplaces;
using Microsoft.Data.Sqlite;

namespace Expim.Web;

public record UnmatchedProduct(string ExternalId, string Name);
public record ImportResult(int Added, int Updated, int Unchanged, List<UnmatchedProduct> Unmatched, List<string> Problems);

/// <summary>Загрузка продаж с площадок. Её можно повторять сколько угодно раз: дублей не будет.</summary>
public partial class Store
{
    public ImportResult Import(string marketplaceName, IReadOnlyCollection<MarketplaceSale> incoming)
    {
        int added = 0, updated = 0, unchanged = 0;
        var unmatched = new Dictionary<string, UnmatchedProduct>();
        var problems = new List<string>();

        InTransaction((c, t) =>
        {
            var marketplace = Scalar(c, t, "SELECT id FROM marketplace WHERE name = @n", ("@n", marketplaceName))
                ?? throw new BusinessException("Неизвестная площадка.");

            var matched = new List<(long Product, long Listing, MarketplaceSale Sale)>();
            foreach (var sale in incoming)
            {
                var listing = Query(c, t,
                    "SELECT product_id, id FROM listing WHERE marketplace_id = @m AND external_id = @e",
                    r => (Product: r.GetInt64(0), Id: r.GetInt64(1)), ("@m", marketplace), ("@e", sale.ProductExternalId));
                if (listing.Count == 0)
                    unmatched[sale.ProductExternalId] = new(sale.ProductExternalId, sale.ProductName);
                else
                    matched.Add((listing[0].Product, listing[0].Id, sale));
            }

            // Ошибка по одному товару отменяет загрузку только этого товара.
            foreach (var group in matched.GroupBy(x => x.Product))
            {
                int a = 0, u = 0, same = 0;
                t.Save("product");
                try
                {
                    foreach (var (_, listing, sale) in group)
                        switch (Upsert(c, t, listing, sale))
                        {
                            case Change.Added: a++; break;
                            case Change.Updated: u++; break;
                            default: same++; break;
                        }
                    if (a + u > 0) Recalculate(c, t, group.Key);
                    t.Release("product");
                    (added, updated, unchanged) = (added + a, updated + u, unchanged + same);
                }
                catch (BusinessException e)
                {
                    t.Rollback("product");
                    var name = Query(c, t, "SELECT name FROM product WHERE id = @p", r => r.GetString(0), ("@p", group.Key))[0];
                    problems.Add($"«{name}» не загружен. {e.Message}");
                }
            }
        });
        return new ImportResult(added, updated, unchanged, [.. unmatched.Values], problems);
    }

    /// <summary>Связывает карточку площадки с товаром компании.</summary>
    public void AddListing(string marketplaceName, string externalId, string productName) => InTransaction((c, t) =>
    {
        if (string.IsNullOrWhiteSpace(externalId)) throw new BusinessException("Укажите номер карточки на площадке.");
        var product = Scalar(c, t, "SELECT id FROM product WHERE name = @n", ("@n", productName))
            ?? throw new BusinessException("Товар не найден. Сначала добавьте его поступление.");
        var marketplace = Scalar(c, t, "SELECT id FROM marketplace WHERE name = @n", ("@n", marketplaceName))
            ?? throw new BusinessException("Неизвестная площадка.");
        if (Scalar(c, t, "SELECT id FROM listing WHERE marketplace_id = @m AND external_id = @e",
                ("@m", marketplace), ("@e", externalId)) is not null)
            throw new BusinessException("Эта карточка уже связана с товаром.");
        Run(c, t, "INSERT INTO listing(product_id, marketplace_id, external_id) VALUES (@p, @m, @e)",
            ("@p", product), ("@m", marketplace), ("@e", externalId));
    });

    private enum Change { Added, Updated, None }

    private static Change Upsert(SqliteConnection c, SqliteTransaction t, long listing, MarketplaceSale s)
    {
        Check(s.Date, s.Quantity);
        if (s.Revenue < 0) throw new BusinessException($"Операция {s.ExternalId}: отрицательная выручка.");
        var now = (Date: Iso(s.Date)!, Quantity: (long)s.Quantity, Revenue: ToKopecks(s.Revenue),
            Commission: ToKopecks(s.Commission), Logistics: ToKopecks(s.Logistics), Ads: ToKopecks(s.Ads));

        var existing = Scalar(c, t, "SELECT id FROM sale WHERE listing_id = @l AND external_id = @e",
            ("@l", listing), ("@e", s.ExternalId));
        if (existing is null)
        {
            var id = Scalar(c, t, """
                INSERT INTO sale(listing_id, sale_date, quantity, revenue, external_id)
                VALUES (@l, @d, @q, @r, @e) RETURNING id
                """, ("@l", listing), ("@d", now.Date), ("@q", now.Quantity), ("@r", now.Revenue), ("@e", s.ExternalId));
            InsertExpenses(c, t, id!.Value, now.Commission, now.Logistics, now.Ads);
            return Change.Added;
        }

        var before = Query(c, t, """
            SELECT s.sale_date, s.quantity, s.revenue,
                   SUM(CASE WHEN e.type = 'commission' THEN e.amount ELSE 0 END),
                   SUM(CASE WHEN e.type = 'logistics'  THEN e.amount ELSE 0 END),
                   SUM(CASE WHEN e.type = 'ads'        THEN e.amount ELSE 0 END)
            FROM sale s LEFT JOIN expense e ON e.sale_id = s.id WHERE s.id = @s GROUP BY s.id
            """, r => (Date: r.GetString(0), Quantity: r.GetInt64(1), Revenue: r.GetInt64(2),
                Commission: r.GetInt64(3), Logistics: r.GetInt64(4), Ads: r.GetInt64(5)), ("@s", existing))[0];
        if (before == now) return Change.None;

        // Площадка исправила операцию задним числом.
        Run(c, t, "UPDATE sale SET sale_date = @d, quantity = @q, revenue = @r WHERE id = @s",
            ("@d", now.Date), ("@q", now.Quantity), ("@r", now.Revenue), ("@s", existing));
        Run(c, t, "DELETE FROM expense WHERE sale_id = @s", ("@s", existing));
        InsertExpenses(c, t, existing.Value, now.Commission, now.Logistics, now.Ads);
        return Change.Updated;
    }

    private static long ToKopecks(decimal rub) => (long)Math.Round(rub * 100, MidpointRounding.AwayFromZero);
}
