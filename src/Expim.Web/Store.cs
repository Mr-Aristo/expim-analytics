using Microsoft.Data.Sqlite;

namespace Expim.Web;

/// <summary>Хранение данных и отчёт. Каждая запись и пересчёт FIFO идут в одной транзакции.</summary>
public partial class Store
{
    internal const string DemoOzonCard = "OZ-112233";

    private readonly string _connectionString;

    /// <param name="demo">Заполнить пустую базу данными из задания.</param>
    public Store(string path, bool demo = true)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = full, ForeignKeys = true }.ToString();

        using var c = Open();
        using var t = c.BeginTransaction();
        Run(c, t, Sql("schema.sql"));
        if (Scalar(c, t, "SELECT COUNT(*) FROM marketplace") == 0)
        {
            AddMarketplaces(c, t);
            if (demo) Seed(c, t);
        }
        t.Commit();
    }

    public void AddReceipt(NewReceipt r)
    {
        Check(r.Date, r.Quantity);
        var cost = Kopecks(r.UnitCost, "Цена закупки");
        InTransaction((c, t) => InsertReceipt(c, t, r.Date, r.Product, r.Quantity, cost));
    }

    public void AddSale(NewSale s)
    {
        Check(s.Date, s.Quantity);
        var price = Kopecks(s.UnitPrice, "Цена продажи");
        var commission = Kopecks(s.Commission, "Комиссия");
        var logistics = Kopecks(s.Logistics, "Логистика");
        var ads = Kopecks(s.Ads, "Реклама");
        InTransaction((c, t) =>
            InsertSale(c, t, s.Date, s.Marketplace, s.Product, s.Quantity, price * s.Quantity, commission, logistics, ads));
    }

    /// <summary>Возвращает исходные данные из задания.</summary>
    public void Reset() => InTransaction((c, t) =>
    {
        Run(c, t, """
            DELETE FROM cost_allocation; DELETE FROM expense; DELETE FROM sale; DELETE FROM receipt;
            DELETE FROM listing; DELETE FROM product;
            """);
        Seed(c, t);
    });

    public Report GetReport(DateOnly? from, DateOnly? to)
    {
        if (from > to) throw new BusinessException("Начало периода позже его конца.");

        using var c = Open();
        using var t = c.BeginTransaction(deferred: true); // все запросы видят одно состояние базы
        var period = new (string, object?)[] { ("@from", Iso(from)), ("@to", Iso(to)) };

        var parts = Query(c, t, """
            SELECT a.sale_id, r.id, r.receipt_date, a.quantity, r.unit_cost
            FROM cost_allocation a JOIN receipt r ON r.id = a.receipt_id JOIN sale s ON s.id = a.sale_id
            WHERE (@from IS NULL OR s.sale_date >= @from) AND (@to IS NULL OR s.sale_date <= @to)
            ORDER BY r.receipt_date, r.id
            """,
            r => (SaleId: r.GetInt64(0), Part: new CostPart(r.GetInt64(1), Date(r, 2), r.GetInt32(3),
                Rub(r.GetInt64(4)), Rub(r.GetInt64(3) * r.GetInt64(4)))), period)
            .ToLookup(x => x.SaleId, x => x.Part);

        var sales = Query(c, t, Sql("sales_report.sql"), r => new SaleRow(
            r.GetInt64(0), Date(r, 1), r.GetString(2), r.GetString(3), r.GetInt32(4),
            Rub(r.GetInt64(5)), Rub(r.GetInt64(6)), Rub(r.GetInt64(7)), Rub(r.GetInt64(8)), Rub(r.GetInt64(9)),
            parts[r.GetInt64(0)].ToList()), period);

        var lots = Query(c, t, Sql("stock.sql"), r => new LotRow(
            r.GetInt64(0), Date(r, 1), r.GetString(2), r.GetInt32(3), Rub(r.GetInt64(4)), r.GetInt32(5)),
            ("@to", Iso(to)));

        return new Report(
            Summary.Of("Итого", sales),
            Group(sales, s => s.Product),
            Group(sales, s => s.Marketplace),
            lots.GroupBy(l => l.Product)
                .Select(g => new StockRow(g.Key, g.Sum(l => l.Remaining), g.Sum(l => l.RemainingCost)))
                .OrderByDescending(s => s.Cost).ToList(),
            lots.Sum(l => l.RemainingCost),
            sales,
            // Поступления показываем за период, а остаток по ним: на конец периода.
            lots.Where(l => from is null || l.Date >= from).ToList());
    }

    public List<string> Products()
    {
        using var c = Open();
        return Query(c, null, "SELECT name FROM product ORDER BY name", r => r.GetString(0));
    }

    private static List<Summary> Group(List<SaleRow> sales, Func<SaleRow, string> key) =>
        sales.GroupBy(key).Select(g => Summary.Of(g.Key, g.ToList())).OrderByDescending(s => s.Profit).ToList();

    // ---------- запись ----------

    private static void InsertReceipt(SqliteConnection c, SqliteTransaction t,
        DateOnly date, string productName, int quantity, long unitCost)
    {
        var name = productName?.Trim() ?? "";
        if (name.Length is 0 or > 100) throw new BusinessException("Укажите название товара (до 100 символов).");
        Run(c, t, "INSERT INTO product(name) VALUES (@n) ON CONFLICT(name) DO NOTHING", ("@n", name));
        var product = Scalar(c, t, "SELECT id FROM product WHERE name = @n", ("@n", name))!.Value;

        Run(c, t, "INSERT INTO receipt(product_id, receipt_date, quantity, unit_cost) VALUES (@p, @d, @q, @c)",
            ("@p", product), ("@d", Iso(date)), ("@q", quantity), ("@c", unitCost));
        Recalculate(c, t, product);
    }

    private static void InsertSale(SqliteConnection c, SqliteTransaction t, DateOnly date, string marketplaceName,
        string productName, int quantity, long revenue, long commission, long logistics, long ads)
    {
        var product = Scalar(c, t, "SELECT id FROM product WHERE name = @n", ("@n", productName))
            ?? throw new BusinessException("Товар не найден. Сначала добавьте его поступление.");
        var marketplace = Scalar(c, t, "SELECT id FROM marketplace WHERE name = @n", ("@n", marketplaceName))
            ?? throw new BusinessException("Неизвестная площадка.");

        // Для ручного ввода карточка создаётся сама. При загрузке из API нужна настоящая: см. Store.Import.cs.
        var listing = Scalar(c, t, "SELECT id FROM listing WHERE product_id = @p AND marketplace_id = @m",
            ("@p", product), ("@m", marketplace));
        listing ??= Scalar(c, t,
            "INSERT INTO listing(product_id, marketplace_id, external_id) VALUES (@p, @m, @e) RETURNING id",
            ("@p", product), ("@m", marketplace), ("@e", $"DEMO-{marketplace}-{product}"));

        var sale = Scalar(c, t,
            "INSERT INTO sale(listing_id, sale_date, quantity, revenue) VALUES (@l, @d, @q, @p) RETURNING id",
            ("@l", listing), ("@d", Iso(date)), ("@q", quantity), ("@p", revenue));

        InsertExpenses(c, t, sale!.Value, commission, logistics, ads);
        Recalculate(c, t, product);
    }

    private static void InsertExpenses(SqliteConnection c, SqliteTransaction t, long sale,
        long commission, long logistics, long ads)
    {
        foreach (var (type, amount) in new[] { ("commission", commission), ("logistics", logistics), ("ads", ads) })
            Run(c, t, "INSERT INTO expense(sale_id, type, amount) VALUES (@s, @t, @a)",
                ("@s", sale), ("@t", type), ("@a", amount));
    }

    /// <summary>
    /// Заново раскладывает ВСЕ продажи товара по партиям. Поэтому запись задним числом
    /// правильно меняет себестоимость всех следующих продаж.
    /// </summary>
    private static void Recalculate(SqliteConnection c, SqliteTransaction t, long product)
    {
        var lots = Query(c, t, "SELECT id, receipt_date, quantity FROM receipt WHERE product_id = @p",
            r => new Lot(r.GetInt64(0), Date(r, 1), r.GetInt32(2)), ("@p", product));
        var sales = Query(c, t, """
            SELECT s.id, s.sale_date, s.quantity FROM sale s JOIN listing l ON l.id = s.listing_id
            WHERE l.product_id = @p
            """, r => new SaleLine(r.GetInt64(0), Date(r, 1), r.GetInt32(2)), ("@p", product));

        var allocations = CostCalculator.AssignLots(lots, sales); // не хватает товара: исключение и откат транзакции

        Run(c, t, "DELETE FROM cost_allocation WHERE receipt_id IN (SELECT id FROM receipt WHERE product_id = @p)",
            ("@p", product));
        foreach (var a in allocations)
            Run(c, t, "INSERT INTO cost_allocation(sale_id, receipt_id, quantity) VALUES (@s, @r, @q)",
                ("@s", a.SaleId), ("@r", a.ReceiptId), ("@q", a.Quantity));
    }

    private static void AddMarketplaces(SqliteConnection c, SqliteTransaction t) =>
        Run(c, t, "INSERT INTO marketplace(code, name) VALUES ('ozon', 'Ozon'), ('wb', 'Wildberries')");

    /// <summary>Данные из задания. Год в нём не указан, принят 2026.</summary>
    private static void Seed(SqliteConnection c, SqliteTransaction t)
    {
        InsertReceipt(c, t, new(2026, 12, 1), "Товар А", 1, 800_00);
        InsertReceipt(c, t, new(2026, 12, 3), "Товар А", 3, 1000_00);
        InsertReceipt(c, t, new(2026, 12, 4), "Товар Б", 5, 600_00);

        InsertSale(c, t, new(2026, 12, 5), "Ozon", "Товар А", 2, 3000_00, 300_00, 100_00, 150_00);
        InsertSale(c, t, new(2026, 12, 6), "Wildberries", "Товар А", 1, 1500_00, 150_00, 50_00, 100_00);
        InsertSale(c, t, new(2026, 12, 7), "Ozon", "Товар Б", 2, 2400_00, 240_00, 120_00, 80_00);

        // Карточка для имитации загрузки с Ozon.
        Run(c, t, """
            INSERT INTO listing(product_id, marketplace_id, external_id)
            SELECT p.id, m.id, @e FROM product p, marketplace m WHERE p.name = 'Товар Б' AND m.code = 'ozon'
            """, ("@e", DemoOzonCard));
    }

    // ---------- проверки и мелкие помощники ----------

    private static void Check(DateOnly date, int quantity)
    {
        if (date.Year is < 2000 or > 2100) throw new BusinessException("Проверьте дату.");
        if (quantity is < 1 or > 1_000_000) throw new BusinessException("Количество должно быть от 1 до 1 000 000.");
    }

    private static long Kopecks(decimal rub, string field)
    {
        if (rub is < 0 or > 100_000_000) throw new BusinessException($"{field}: сумма должна быть от 0 до 100 000 000 ₽.");
        var kopecks = rub * 100;
        if (kopecks != decimal.Truncate(kopecks)) throw new BusinessException($"{field}: не больше двух знаков после запятой.");
        return (long)kopecks;
    }

    private static decimal Rub(long kopecks) => kopecks / 100m;
    private static string? Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd");
    private static DateOnly Date(SqliteDataReader r, int i) => DateOnly.ParseExact(r.GetString(i), "yyyy-MM-dd");

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    private void InTransaction(Action<SqliteConnection, SqliteTransaction> work)
    {
        using var c = Open();
        using var t = c.BeginTransaction(); // BEGIN IMMEDIATE: две записи не считают FIFO одновременно
        work(c, t);
        t.Commit(); // до этой строки не дошли: Dispose откатит всё
    }

    private static string Sql(string name)
    {
        using var s = typeof(Store).Assembly.GetManifestResourceStream(name)!;
        return new StreamReader(s).ReadToEnd();
    }

    private static SqliteCommand Command(SqliteConnection c, SqliteTransaction? t, string sql, (string, object?)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static void Run(SqliteConnection c, SqliteTransaction? t, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, t, sql, args);
        cmd.ExecuteNonQuery();
    }

    private static long? Scalar(SqliteConnection c, SqliteTransaction? t, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, t, sql, args);
        return (long?)cmd.ExecuteScalar();
    }

    private static List<T> Query<T>(SqliteConnection c, SqliteTransaction? t, string sql,
        Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var cmd = Command(c, t, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }
}
