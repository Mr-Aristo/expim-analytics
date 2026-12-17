using System.Net;
using System.Text;
using Expim.Web;
using Expim.Web.Marketplaces;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Expim.Tests;

/// <summary>Подменяет сеть: отдаёт заранее записанные ответы вместо настоящей площадки.</summary>
internal class FakeHttp(Func<string, string, HttpResponseMessage> answer) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        answer(request.RequestUri!.AbsolutePath, await request.Content!.ReadAsStringAsync(ct));

    public HttpClient Client() => new(this) { BaseAddress = new Uri("https://example.test/") };

    public static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public class MarketplaceClientTests
{
    private static DateOnly Day(int d) => new(2026, 12, d);

    [Fact]
    public async Task Wildberries_joins_sale_and_delivery_rows_and_retries_on_limit()
    {
        var calls = 0;
        var fake = new FakeHttp((_, _) =>
        {
            if (++calls == 1)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.Add("X-Ratelimit-Retry", "0");
                return limited;
            }
            return FakeHttp.Json("""
                [
                  {"rrdId":1,"srid":"a1","nmId":555,"sellerOperName":"Логистика","docTypeName":"","quantity":0,"deliveryService":"50"},
                  {"rrdId":2,"srid":"a1","nmId":555,"title":"Тарелка","docTypeName":"Продажа","sellerOperName":"Продажа",
                   "saleDt":"2026-12-06T00:00:00Z","quantity":1,"retailPriceWithDisc":"1500.00","forPay":"1350.50","deliveryService":"0"},
                  {"rrdId":3,"srid":"","nmId":0,"sellerOperName":"Хранение","quantity":0,"paidStorage":"70.25"}
                ]
                """);
        });

        var data = await new WildberriesClient(fake.Client()).GetSalesAsync(Day(1), Day(10), default);

        Assert.Equal(new MarketplaceSale("a1", "555", "Тарелка", Day(6), 1, 1500m, 149.50m, 50m, 0m), Assert.Single(data.Sales));
        Assert.Contains(data.Warnings, w => w.Contains("хранение") && w.Contains("70"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Ozon_reads_all_pages_and_collects_expenses_of_one_sale()
    {
        var fake = new FakeHttp((path, body) => FakeHttp.Json(path switch
        {
            "/v1/finance/accrual/types" => """{"accrual_types":[{"id":7,"name":"PayPerClick"},{"id":8,"name":"Acquiring"}]}""",
            "/v2/posting/fbo/get" => """{"result":{"products":[{"sku":222,"name":"Кружка","quantity":2}]}}""",
            _ when body.Contains("\"last_id\":\"\"") => """
                {"last_id":"next","accruals":[{"accrued_category":"POSTING","date":"2026-12-05","unit_number":"P-1",
                  "total_amount":{"amount":"2600.00"},
                  "posting":{"delivery_schema":"FBO","products":[{"sku":222,
                    "commission":{"sale_amount":{"amount":"3000.00"},"commission":{"amount":"-300.00"}},
                    "delivery":{"total_accrued":{"amount":"-100.00"}}}]}}]}
                """,
            _ => """
                {"last_id":"","accruals":[{"accrued_category":"ITEM","date":"2026-12-05","unit_number":"P-1",
                  "item_fees":{"fees":[{"sku":222,"fees":[{"type_id":7,"accrued":{"amount":"-150.00"}},
                                                          {"type_id":8,"accrued":{"amount":"-45.50"}}]}]}}]}
                """,
        }));

        var data = await new OzonClient(fake.Client()).GetSalesAsync(Day(5), Day(5), default);

        Assert.Equal(new MarketplaceSale("P-1:222", "222", "Кружка", Day(5), 2, 3000m, 345.50m, 100m, 150m), Assert.Single(data.Sales));
        Assert.Empty(data.Warnings);
    }
}

public class ImportTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"expim-{Guid.NewGuid():N}.db");
    private readonly Store _store;

    public ImportTests()
    {
        _store = new Store(_path);
        _store.AddListing("Wildberries", "555", "Товар Б");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private static readonly MarketplaceSale Sale = new("a1", "555", "Б", new(2026, 12, 8), 1, 1200m, 120m, 60m, 0m);

    [Fact]
    public void Repeated_import_creates_no_duplicates()
    {
        Assert.Equal((1, 0, 0), Counts(_store.Import("Wildberries", [Sale])));
        Assert.Equal((0, 0, 1), Counts(_store.Import("Wildberries", [Sale])));
        Assert.Equal(1610m + 420m, _store.GetReport(null, null).Total.Profit); // 1200 − 600 − 180
    }

    [Fact]
    public void Changed_operation_is_updated()
    {
        _store.Import("Wildberries", [Sale]);
        Assert.Equal((0, 1, 0), Counts(_store.Import("Wildberries", [Sale with { Logistics = 160m }])));
        Assert.Equal(1610m + 320m, _store.GetReport(null, null).Total.Profit);
    }

    [Fact]
    public void Unknown_card_is_reported_and_shortage_rejects_only_its_product()
    {
        _store.AddListing("Wildberries", "444", "Товар А");
        var r = _store.Import("Wildberries",
        [
            Sale,
            Sale with { ExternalId = "a2", ProductExternalId = "444", Quantity = 50 },
            Sale with { ExternalId = "a3", ProductExternalId = "999" },
        ]);

        Assert.Equal((1, 0, 0), Counts(r));
        Assert.Equal("999", Assert.Single(r.Unmatched).ExternalId);
        Assert.Contains("Товар А", Assert.Single(r.Problems));
        Assert.Equal(4, _store.GetReport(null, null).Sales.Count);
    }

    [Fact]
    public async Task Failure_of_one_marketplace_does_not_stop_the_other()
    {
        var rejected = new FakeHttp((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"detail":"token is malformed"}"""),
        });
        var sync = new MarketplaceSync([new WildberriesClient(rejected.Client()), new DemoClient("Ozon")],
            _store, NullLogger<MarketplaceSync>.Instance);

        var r = await sync.RunAsync(new(2026, 12, 1), new(2026, 12, 31), default);

        Assert.Contains("ключ", r[0].Error);
        Assert.Contains("token is malformed", r[0].Error);
        Assert.Equal(1, r[1].Import!.Added);
    }

    private static (int, int, int) Counts(ImportResult r) => (r.Added, r.Updated, r.Unchanged);
}
