namespace Expim.Web.Marketplaces;

public record SyncResult(string Marketplace, ImportResult? Import, List<string> Warnings, string? Error);

/// <summary>Получает продажи со всех подключённых площадок и сохраняет их.</summary>
public class MarketplaceSync(IEnumerable<IMarketplaceClient> clients, Store store, ILogger<MarketplaceSync> log)
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public async Task<List<SyncResult>> RunAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from > to) throw new BusinessException("Начало периода позже его конца.");
        if (to.DayNumber - from.DayNumber > 92) throw new BusinessException("За один раз можно загрузить не больше трёх месяцев.");
        if (!clients.Any()) throw new BusinessException("Ключи площадок не заданы. Как их подключить, описано в README.");
        if (!await _oneAtATime.WaitAsync(0, ct)) throw new BusinessException("Загрузка уже идёт. Дождитесь её окончания.");
        try
        {
            var results = new List<SyncResult>();
            foreach (var client in clients)
            {
                try
                {
                    var data = await client.GetSalesAsync(from, to, ct);
                    results.Add(new(client.Marketplace, store.Import(client.Marketplace, data.Sales), data.Warnings, null));
                }
                catch (Exception e) when (!ct.IsCancellationRequested) // сбой одной площадки не мешает другой
                {
                    log.LogError(e, "Загрузка {Marketplace} не удалась", client.Marketplace);
                    results.Add(new(client.Marketplace, null, [], e is BusinessException
                        ? e.Message
                        : "Площадка недоступна или прислала неожиданный ответ. Подробности в журнале."));
                }
            }
            return results;
        }
        finally { _oneAtATime.Release(); }
    }
}

/// <summary>Загрузка по расписанию. Каждый раз перечитывает последние 45 дней: площадки меняют данные задним числом.</summary>
public class MarketplaceSyncSchedule(MarketplaceSync sync, IConfiguration config, ILogger<MarketplaceSyncSchedule> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var minutes = config.GetValue("Marketplaces:AutoSyncMinutes", 0);
        if (minutes <= 0) return;

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
        do
        {
            try
            {
                var today = DateOnly.FromDateTime(DateTime.Today);
                foreach (var r in await sync.RunAsync(today.AddDays(-45), today, ct))
                    log.LogInformation("{Marketplace}: {Result}", r.Marketplace, r.Error ?? r.Import?.ToString());
            }
            catch (BusinessException e) { log.LogWarning("Загрузка по расписанию пропущена: {Reason}", e.Message); }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
