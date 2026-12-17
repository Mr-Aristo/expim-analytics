namespace Expim.Web.Marketplaces;

/// <summary>Имитация площадки для проверки без ключей. Данные вымышленные.</summary>
public class DemoClient(string marketplace) : IMarketplaceClient
{
    public string Marketplace => marketplace;

    public Task<MarketplaceData> GetSalesAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        // Карточка Ozon уже связана с «Товар Б», карточка WB ещё нет: так видно оба случая.
        MarketplaceSale[] sales = marketplace == "Ozon"
            ? [new("OZ-5001", Store.DemoOzonCard, "Товар Б (карточка Ozon)", new(2026, 12, 8), 1, 1200m, 120m, 60m, 40m)]
            : [new("WB-7001", "WB-778899", "Товар Б (карточка WB)", new(2026, 12, 9), 1, 1150m, 138m, 55m, 0m)];
        return Task.FromResult(new MarketplaceData([.. sales.Where(s => s.Date >= from && s.Date <= to)], []));
    }
}
