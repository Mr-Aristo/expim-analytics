global using Xunit;
using Expim.Web;
using Microsoft.Data.Sqlite;

namespace Expim.Tests;

public class CostCalculatorTests
{
    private static DateOnly Day(int d) => new(2026, 12, d);

    [Fact]
    public void Sale_takes_oldest_lot_first_and_continues_with_next()
    {
        // Партии намеренно переданы не по порядку.
        var result = CostCalculator.AssignLots([new(2, Day(3), 3), new(1, Day(1), 1)], [new(10, Day(5), 2)]);

        Assert.Equal([new Allocation(10, 1, 1), new Allocation(10, 2, 1)], result);
    }

    [Fact]
    public void Lot_received_after_sale_cannot_cover_it() =>
        Assert.Throws<BusinessException>(() => CostCalculator.AssignLots([new(1, Day(6), 5)], [new(10, Day(5), 1)]));
}

/// <summary>Проверки на настоящей базе SQLite: каждый тест получает свой файл с данными из задания.</summary>
public class StoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"expim-{Guid.NewGuid():N}.db");
    private readonly Store _store;

    public StoreTests() => _store = new Store(_path);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private static DateOnly Day(int d) => new(2026, 12, d);

    [Fact]
    public void Report_matches_manual_calculation()
    {
        var r = _store.GetReport(null, null);

        Assert.Equal((6900m, 4000m, 1290m, 1610m, 23.3m),
            (r.Total.Revenue, r.Total.Cogs, r.Total.Expenses, r.Total.Profit, r.Total.Margin!.Value));
        Assert.Equal([650m, 200m, 760m], r.Sales.Select(s => s.Profit));
        Assert.Equal(850m, r.ByProduct.Single(p => p.Name == "Товар А").Profit);
        Assert.Equal(1410m, r.ByMarketplace.Single(m => m.Name == "Ozon").Profit);
        Assert.Equal(2800m, r.StockCost);
    }

    [Fact]
    public void Backdated_receipt_recalculates_earlier_sales()
    {
        _store.AddReceipt(new(Day(2), "Товар А", 1, 900m));

        var r = _store.GetReport(null, null);
        Assert.Equal(1700m, r.Sales[0].Cogs); // было 800 + 1000, стало 800 + 900
        Assert.Equal(1710m, r.Total.Profit);
    }

    [Fact]
    public void Period_filter_does_not_change_cost()
    {
        var r = _store.GetReport(Day(6), Day(6));

        // Дешёвую партию уже забрала продажа 05.12, хотя её нет в выбранном периоде.
        Assert.Equal(1000m, Assert.Single(r.Sales).Cogs);
        Assert.Equal(200m, r.Total.Profit);
        Assert.Equal(1000m + 3000m, r.StockCost); // остаток на конец 06.12
    }

    [Fact]
    public void Oversell_is_rejected_and_nothing_is_saved()
    {
        Assert.Throws<BusinessException>(() =>
            _store.AddSale(new(Day(8), "Ozon", "Товар А", 2, 1500m, 0, 0, 0))); // в остатке только 1

        Assert.Equal(1610m, _store.GetReport(null, null).Total.Profit);
        Assert.Equal(3, _store.GetReport(null, null).Sales.Count);
    }

    [Fact]
    public void Purchases_always_equal_cost_of_sales_plus_stock()
    {
        _store.AddReceipt(new(Day(2), "Товар А", 7, 333.33m));
        _store.AddSale(new(Day(9), "Wildberries", "Товар А", 5, 1400m, 10.5m, 20m, 0));

        var r = _store.GetReport(null, null);
        Assert.Equal(r.Receipts.Sum(x => x.Quantity * x.UnitCost), r.Total.Cogs + r.StockCost);
    }
}
