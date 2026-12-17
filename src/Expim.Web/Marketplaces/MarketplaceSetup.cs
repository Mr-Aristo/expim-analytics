namespace Expim.Web.Marketplaces;

/// <summary>Единственное место, где выбирается источник данных: имитация (Demo) или настоящие API (Live).</summary>
public static class MarketplaceSetup
{
    public static bool IsLive(this IConfiguration config) =>
        config["Marketplaces:Mode"]?.ToLowerInvariant() switch
        {
            "live" => true,
            "demo" or null or "" => false,
            var other => throw new InvalidOperationException($"Marketplaces:Mode = '{other}'. Допустимо: Demo или Live."),
        };

    public static void AddMarketplaces(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<MarketplaceSync>();
        services.AddHostedService<MarketplaceSyncSchedule>();

        if (!config.IsLive())
        {
            services.AddSingleton<IMarketplaceClient>(new DemoClient("Ozon"));
            services.AddSingleton<IMarketplaceClient>(new DemoClient("Wildberries"));
            return;
        }

        // Площадка без ключа просто не подключается.
        var ozon = config.GetSection("Marketplaces:Ozon");
        if (ozon["ClientId"] is { Length: > 0 } clientId && ozon["ApiKey"] is { Length: > 0 } apiKey)
            services.AddSingleton<IMarketplaceClient>(new OzonClient(
                Http("https://api-seller.ozon.ru/", ("Client-Id", clientId), ("Api-Key", apiKey))));

        if (config["Marketplaces:Wildberries:Token"] is { Length: > 0 } token)
            services.AddSingleton<IMarketplaceClient>(new WildberriesClient(
                Http("https://finance-api.wildberries.ru/", ("Authorization", token))));
    }

    private static HttpClient Http(string address, params (string Name, string Value)[] headers)
    {
        // PooledConnectionLifetime: долгоживущий клиент заметит смену адреса сервера в DNS.
        var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            BaseAddress = new Uri(address),
            Timeout = TimeSpan.FromMinutes(2),
        };
        foreach (var (name, value) in headers) http.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
        return http;
    }
}
