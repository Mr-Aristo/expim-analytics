namespace Expim.Web;

// Входные данные. Деньги в рублях, внутри системы переводятся в копейки.
public record NewReceipt(DateOnly Date, string Product, int Quantity, decimal UnitCost);
public record NewSale(DateOnly Date, string Marketplace, string Product, int Quantity, decimal UnitPrice,
    decimal Commission, decimal Logistics, decimal Ads);

// Из каких партий сложилась себестоимость продажи.
public record CostPart(long ReceiptId, DateOnly ReceiptDate, int Quantity, decimal UnitCost, decimal Amount);

public record SaleRow(long Id, DateOnly Date, string Marketplace, string Product, int Quantity,
    decimal Revenue, decimal Cogs, decimal Commission, decimal Logistics, decimal Ads, List<CostPart> CostParts)
{
    public decimal UnitPrice => Math.Round(Revenue / Quantity, 2, MidpointRounding.AwayFromZero);
    public decimal Expenses => Commission + Logistics + Ads;
    public decimal Profit => Revenue - Cogs - Expenses;
}

public record LotRow(long Id, DateOnly Date, string Product, int Quantity, decimal UnitCost, int Remaining)
{
    public decimal RemainingCost => Remaining * UnitCost;
}

/// <summary>Показатели группы продаж. Итог, товары и площадки считаются одним и тем же кодом.</summary>
public record Summary(string Name, int Quantity, decimal Revenue, decimal Cogs,
    decimal Commission, decimal Logistics, decimal Ads)
{
    public decimal Expenses => Commission + Logistics + Ads;
    public decimal Profit => Revenue - Cogs - Expenses;

    /// <summary>Прибыль / выручка, %. Нет выручки: маржи нет (а не 0 %).</summary>
    public decimal? Margin => Revenue == 0 ? null : Math.Round(Profit / Revenue * 100, 1, MidpointRounding.AwayFromZero);

    public static Summary Of(string name, IReadOnlyCollection<SaleRow> s) => new(name,
        s.Sum(x => x.Quantity), s.Sum(x => x.Revenue), s.Sum(x => x.Cogs),
        s.Sum(x => x.Commission), s.Sum(x => x.Logistics), s.Sum(x => x.Ads));
}

public record StockRow(string Product, int Quantity, decimal Cost);

public record Report(Summary Total, List<Summary> ByProduct, List<Summary> ByMarketplace,
    List<StockRow> Stock, decimal StockCost, List<SaleRow> Sales, List<LotRow> Receipts);

public record NewListing(string Marketplace, string ExternalId, string Product);
public record SyncPeriod(DateOnly From, DateOnly To);
