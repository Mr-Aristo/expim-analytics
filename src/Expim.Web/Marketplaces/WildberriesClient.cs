namespace Expim.Web.Marketplaces;

/// <summary>
/// Wildberries: детализация отчёта реализации, POST /api/finance/v1/sales-reports/detailed.
/// Документация: https://dev.wildberries.ru, раздел «Финансовые отчёты». Нужен токен категории «Финансы».
/// </summary>
public class WildberriesClient(HttpClient http) : IMarketplaceClient
{
    private const int PageSize = 100_000;
    private const int LookbackDays = 30;

    private static readonly string[] Fields =
    [
        "rrdId", "srid", "nmId", "title", "docTypeName", "sellerOperName", "saleDt", "quantity",
        "retailPriceWithDisc", "forPay", "deliveryService", "penalty", "paidStorage", "deduction", "paidAcceptance",
    ];

    public string Marketplace => "Wildberries";

    public async Task<MarketplaceData> GetSalesAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        // Доставка часто попадает в отчёт раньше самой продажи, поэтому читаем с запасом.
        var rows = await LoadRowsAsync(from.AddDays(-LookbackDays), to, ct);

        var sales = new List<MarketplaceSale>();
        var returns = 0;
        var unassigned = 0m;

        // Продажа, доставка и возврат приходят разными строками с общим номером заказа srid.
        foreach (var order in rows.GroupBy(r => r.Srid ?? ""))
        {
            unassigned += order.Sum(r => r.Penalty + r.PaidStorage + r.Deduction + r.PaidAcceptance);

            var sold = order.Where(r => r.DocTypeName == "Продажа" && r.SellerOperName == "Продажа" && r.Quantity > 0).ToList();
            returns += order.Count(r => r.DocTypeName == "Возврат" && r.SellerOperName == "Возврат");
            var logistics = order.Sum(r => r.DeliveryService);

            if (order.Key == "" || sold.Count == 0)
            {
                unassigned += logistics;
                continue;
            }

            var first = sold[0];
            var date = DateOnly.FromDateTime(first.SaleDt!.Value.DateTime);
            if (date < from || date > to) continue;

            // Выручка: цена продавца с его скидкой. Комиссия: всё, что площадка удержала до перечисления.
            var revenue = sold.Sum(r => r.RetailPriceWithDisc * r.Quantity);
            sales.Add(new MarketplaceSale(order.Key, first.NmId.ToString(), first.Title ?? "", date,
                sold.Sum(r => r.Quantity), revenue, revenue - sold.Sum(r => r.ForPay), logistics, Ads: 0));
        }

        var warnings = new List<string>();
        if (sales.Count > 0) warnings.Add("Реклама Wildberries не загружена: для неё нужен отдельный API продвижения.");
        if (returns > 0) warnings.Add($"Возвратов: {returns}. Прототип их не учитывает, прибыль завышена.");
        if (unassigned != 0)
            warnings.Add($"Расходы без привязки к продаже (хранение, штрафы, доставка без выкупа), с запасом {LookbackDays} дней: {unassigned:0.00} ₽. В прибыль не вошли.");
        return new MarketplaceData(sales, warnings);
    }

    private async Task<List<Row>> LoadRowsAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var all = new List<Row>();
        long lastId = 0;
        while (true)
        {
            var page = await MarketplaceHttp.PostAsync<List<Row>>(http, "api/finance/v1/sales-reports/detailed", new
            {
                dateFrom = from.ToString("yyyy-MM-dd"),
                dateTo = to.ToString("yyyy-MM-dd"),
                period = "daily",
                limit = PageSize,
                rrdId = lastId,
                fields = Fields,
            }, ct);
            if (page is null or { Count: 0 }) return all; // 204: данных больше нет
            all.AddRange(page);
            if (page.Count < PageSize) return all; // лимит 1 запрос в минуту, лишний раз не спрашиваем
            lastId = page[^1].RrdId;
        }
    }

    private record Row(long RrdId, string? Srid, long NmId, string? Title, string? DocTypeName, string? SellerOperName,
        DateTimeOffset? SaleDt, int Quantity, decimal RetailPriceWithDisc, decimal ForPay, decimal DeliveryService,
        decimal Penalty, decimal PaidStorage, decimal Deduction, decimal PaidAcceptance);
}
