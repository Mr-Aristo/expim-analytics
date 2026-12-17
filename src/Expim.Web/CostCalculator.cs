namespace Expim.Web;

public record Lot(long Id, DateOnly Date, int Quantity);
public record SaleLine(long Id, DateOnly Date, int Quantity);
public record Allocation(long SaleId, long ReceiptId, int Quantity);

/// <summary>Ошибка бизнес-правила: её текст можно показать пользователю.</summary>
public class BusinessException(string message) : Exception(message);

/// <summary>
/// Определяет, из каких закупочных партий взят проданный товар, то есть его себестоимость.
/// Метод FIFO: первым пришёл, первым продан.
/// </summary>
public static class CostCalculator
{
    /// <summary>
    /// Распределяет продажи одного товара по партиям: сначала списывается самая ранняя.
    /// Чистая функция: не знает ни о базе, ни о деньгах, поэтому её легко проверить тестом.
    /// </summary>
    public static List<Allocation> AssignLots(IEnumerable<Lot> lots, IEnumerable<SaleLine> sales)
    {
        // Id в сортировке нужен, чтобы порядок внутри одного дня был всегда одинаковым.
        var queue = lots.OrderBy(l => l.Date).ThenBy(l => l.Id).ToList();
        var result = new List<Allocation>();
        var index = 0;
        var left = queue.Count > 0 ? queue[0].Quantity : 0;

        foreach (var sale in sales.OrderBy(s => s.Date).ThenBy(s => s.Id))
        {
            var need = sale.Quantity;
            while (need > 0)
            {
                // Партия, пришедшая позже продажи, закрыть эту продажу не может.
                if (index >= queue.Count || queue[index].Date > sale.Date)
                    throw new BusinessException(
                        $"Недостаточно товара на {sale.Date:dd.MM.yyyy}: не хватает {need} шт. " +
                        "Проверьте дату и количество или сначала добавьте поступление.");

                var take = Math.Min(need, left);
                result.Add(new Allocation(sale.Id, queue[index].Id, take));
                need -= take;
                left -= take;

                if (left == 0 && ++index < queue.Count)
                    left = queue[index].Quantity;
            }
        }
        return result;
    }
}
