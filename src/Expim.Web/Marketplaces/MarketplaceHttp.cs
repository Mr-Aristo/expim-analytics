using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Expim.Web.Marketplaces;

/// <summary>Запрос к площадке: ждёт при превышении лимита и повторяет при временной ошибке.</summary>
internal static class MarketplaceHttp
{
    private const int MaxAttempts = 4;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString, // деньги приходят строкой: "376.99"
    };

    /// <returns>null, если площадка ответила 204 «нет данных».</returns>
    public static async Task<T?> PostAsync<T>(HttpClient http, string url, object body, CancellationToken ct) where T : class
    {
        for (var attempt = 1; ; attempt++)
        {
            using var response = await http.PostAsJsonAsync(url, body, ct);
            if (response.StatusCode == HttpStatusCode.NoContent) return null;
            if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<T>(Json, ct);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new BusinessException("Площадка не приняла ключ доступа. Проверьте ключ и его права." + await ReasonAsync(response, ct));

            var temporary = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (!temporary || attempt == MaxAttempts)
                throw new BusinessException($"Площадка вернула ошибку {(int)response.StatusCode} на запрос {url}." + await ReasonAsync(response, ct));

            await Task.Delay(Pause(response, attempt), ct);
        }
    }

    /// <summary>Пояснение самой площадки: Ozon пишет его в message, Wildberries в detail.</summary>
    private static async Task<string> ReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var e = await response.Content.ReadFromJsonAsync<ErrorBody>(Json, ct);
            var text = e?.Message ?? e?.Detail;
            return string.IsNullOrWhiteSpace(text) ? "" : $" Ответ площадки: {text[..Math.Min(text.Length, 200)]}";
        }
        catch (JsonException) { return ""; } // ответ не в формате JSON
    }

    private record ErrorBody(string? Message, string? Detail);

    private static TimeSpan Pause(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta) return delta;
        if (response.Headers.TryGetValues("X-Ratelimit-Retry", out var values)
            && int.TryParse(values.First(), out var seconds)) return TimeSpan.FromSeconds(seconds);
        return TimeSpan.FromSeconds(Math.Pow(2, attempt)); // 2, 4, 8 секунд
    }
}
