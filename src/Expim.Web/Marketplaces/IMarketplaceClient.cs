namespace Expim.Web.Marketplaces;

/// <summary>Продажа в едином виде. Остальная система не знает, с какой площадки она пришла.</summary>
/// <param name="ExternalId">Номер операции на площадке. По нему узнаётся повторная загрузка.</param>
/// <param name="ProductExternalId">Номер карточки товара на площадке.</param>
public record MarketplaceSale(string ExternalId, string ProductExternalId, string ProductName, DateOnly Date,
    int Quantity, decimal Revenue, decimal Commission, decimal Logistics, decimal Ads);

/// <param name="Warnings">Что площадка прислала, но в отчёт не вошло. Показывается пользователю.</param>
public record MarketplaceData(List<MarketplaceSale> Sales, List<string> Warnings);

/// <summary>
/// Источник продаж. Новая площадка: новая реализация этого интерфейса
/// и одна строка регистрации в MarketplaceSetup.
/// </summary>
public interface IMarketplaceClient
{
    string Marketplace { get; }
    Task<MarketplaceData> GetSalesAsync(DateOnly from, DateOnly to, CancellationToken ct);
}
