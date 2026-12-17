using System.Runtime.CompilerServices;
using J = System.Text.Json.Serialization.JsonPropertyNameAttribute;

namespace Expim.Web.Marketplaces;

/// <summary>
/// Ozon: начисления за день, POST /v1/finance/accrual/by-day
/// (заменил /v3/finance/transaction/list, отключённый в 2026 году).
/// Количества в начислениях нет, поэтому его берём из отправления.
/// </summary>
public class OzonClient(HttpClient http) : IMarketplaceClient
{
    private const string PayPerClick = "PayPerClick"; // тип начисления «реклама с оплатой за клик»

    public string Marketplace => "Ozon";

    public async Task<MarketplaceData> GetSalesAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var types = (await MarketplaceHttp.PostAsync<TypesResponse>(http, "v1/finance/accrual/types", new { }, ct))
            ?.AccrualTypes?.ToDictionary(t => t.Id, t => t.Name ?? "") ?? [];

        var lines = new Dictionary<(string Posting, long Sku), Line>();
        var unassigned = 0m;
        var returns = 0;

        await foreach (var a in LoadAccrualsAsync(from, to, ct))
        {
            if (string.IsNullOrEmpty(a.UnitNumber) || (a.Posting is null && a.ItemFees is null))
            {
                unassigned -= Amount(a.TotalAmount);
                continue;
            }

            foreach (var p in a.Posting?.Products ?? [])
            {
                var line = Get(a.UnitNumber, p.Sku);
                var amount = Amount(p.Commission?.SaleAmount);
                line.Logistics -= Amount(p.Delivery?.TotalAccrued); // удержания приходят со знаком минус
                if (amount < 0) { returns++; continue; }            // возврат вместе с его комиссией не учитываем
                line.Revenue += amount;
                line.Commission -= Amount(p.Commission?.Commission);
                if (amount > 0)
                {
                    line.Date = a.Date;
                    line.Scheme = a.Posting!.DeliverySchema ?? "";
                }
            }

            foreach (var item in a.ItemFees?.Fees ?? [])
                foreach (var fee in item.Fees ?? [])
                {
                    var line = Get(a.UnitNumber, item.Sku);
                    if (types.GetValueOrDefault(fee.TypeId) == PayPerClick) line.Ads -= Amount(fee.Accrued);
                    else line.Commission -= Amount(fee.Accrued); // эквайринг и прочие услуги по товару
                }
        }

        var sales = new List<MarketplaceSale>();
        foreach (var posting in lines.GroupBy(x => x.Key.Posting))
        {
            unassigned += posting.Where(x => x.Value.Date is null)
                .Sum(x => x.Value.Commission + x.Value.Logistics + x.Value.Ads);
            var sold = posting.Where(x => x.Value.Date is not null).ToList();
            if (sold.Count == 0) continue;

            var products = await LoadProductsAsync(posting.Key, sold[0].Value.Scheme, ct);
            foreach (var ((number, sku), line) in sold)
            {
                var product = products.FirstOrDefault(p => p.Sku == sku)
                    ?? throw new BusinessException($"Ozon: в отправлении {number} не найден товар {sku}.");
                sales.Add(new MarketplaceSale($"{number}:{sku}", sku.ToString(), product.Name ?? "", line.Date!.Value,
                    product.Quantity, line.Revenue, line.Commission, line.Logistics, line.Ads));
            }
        }

        var warnings = new List<string>();
        if (returns > 0) warnings.Add($"Возвратов: {returns}. Прототип их не учитывает, прибыль завышена.");
        if (unassigned != 0)
            warnings.Add($"Начисления без привязки к продаже (хранение, реклама, услуги): {unassigned:0.00} ₽. В прибыль не вошли.");
        return new MarketplaceData(sales, warnings);

        Line Get(string number, long sku) =>
            lines.TryGetValue((number, sku), out var l) ? l : lines[(number, sku)] = new Line();
    }

    private async IAsyncEnumerable<Accrual> LoadAccrualsAsync(DateOnly from, DateOnly to,
        [EnumeratorCancellation] CancellationToken ct)
    {
        for (var day = from; day <= to; day = day.AddDays(1)) // метод принимает только одну дату
        {
            var lastId = "";
            do
            {
                var page = await MarketplaceHttp.PostAsync<AccrualsResponse>(http, "v1/finance/accrual/by-day",
                    new { date = day.ToString("yyyy-MM-dd"), last_id = lastId }, ct);
                foreach (var a in page?.Accruals ?? []) yield return a;
                lastId = page?.LastId ?? "";
            } while (lastId != "");
        }
    }

    // Один запрос на отправление. При большом числе заказов заменить на методы posting/*/list.
    private async Task<List<PostingProduct>> LoadProductsAsync(string number, string scheme, CancellationToken ct)
    {
        var url = scheme.Contains("FBO", StringComparison.OrdinalIgnoreCase) ? "v2/posting/fbo/get" : "v3/posting/fbs/get";
        var response = await MarketplaceHttp.PostAsync<PostingResponse>(http, url, new { posting_number = number }, ct);
        return response?.Result?.Products ?? [];
    }

    private static decimal Amount(Money? m) => m?.Amount ?? 0;

    private class Line
    {
        public DateOnly? Date;
        public string Scheme = "";
        public decimal Revenue, Commission, Logistics, Ads;
    }

    // Только нужные поля ответов Ozon.
    private record Money(decimal? Amount);
    private record Fee([property: J("type_id")] long TypeId, Money? Accrued);
    private record ItemFee(long Sku, List<Fee>? Fees);
    private record ItemFeeList(List<ItemFee>? Fees);
    private record ProductCommission([property: J("sale_amount")] Money? SaleAmount, Money? Commission);
    private record ProductDelivery([property: J("total_accrued")] Money? TotalAccrued);
    private record AccruedProduct(long Sku, ProductCommission? Commission, ProductDelivery? Delivery);
    private record AccruedPosting([property: J("delivery_schema")] string? DeliverySchema, List<AccruedProduct>? Products);
    private record Accrual(DateOnly Date, [property: J("unit_number")] string? UnitNumber, AccruedPosting? Posting,
        [property: J("item_fees")] ItemFeeList? ItemFees, [property: J("total_amount")] Money? TotalAmount);
    private record AccrualsResponse(List<Accrual>? Accruals, [property: J("last_id")] string? LastId);
    private record AccrualType(long Id, string? Name);
    private record TypesResponse([property: J("accrual_types")] List<AccrualType>? AccrualTypes);
    private record PostingProduct(long Sku, string? Name, int Quantity);
    private record PostingResult(List<PostingProduct>? Products);
    private record PostingResponse(PostingResult? Result);
}
