using Expim.Web;
using Expim.Web.Marketplaces;

var builder = WebApplication.CreateBuilder(args);

// Учебные и настоящие данные лежат в разных файлах и не смешиваются.
var live = builder.Configuration.IsLive();
var folder = builder.Configuration["DataFolder"] ?? Path.Combine(builder.Environment.ContentRootPath, "data");

builder.Services.AddSingleton(new Store(Path.Combine(folder, live ? "live.db" : "demo.db"), demo: !live));
builder.Services.AddMarketplaces(builder.Configuration);

var app = builder.Build();

// Нарушение бизнес-правила: понятный текст и 400. Остальные ошибки: обычный 500 и запись в лог.
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (BusinessException e)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new { error = e.Message });
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/info", () => new { live });
app.MapGet("/api/report", (Store store, DateOnly? from, DateOnly? to) => store.GetReport(from, to));
app.MapGet("/api/products", (Store store) => store.Products());
app.MapPost("/api/receipts", (Store store, NewReceipt r) => { store.AddReceipt(r); return Results.Created(); });
app.MapPost("/api/sales", (Store store, NewSale s) => { store.AddSale(s); return Results.Created(); });
app.MapPost("/api/listings", (Store store, NewListing l) =>
{
    store.AddListing(l.Marketplace, l.ExternalId, l.Product);
    return Results.Created();
});
app.MapPost("/api/sync", (MarketplaceSync sync, SyncPeriod p, CancellationToken ct) => sync.RunAsync(p.From, p.To, ct));
if (!live) app.MapPost("/api/demo/reset", (Store store) => { store.Reset(); return Results.NoContent(); });
app.MapGet("/health", (Store store) => { store.Products(); return "ok"; });

app.Run();
