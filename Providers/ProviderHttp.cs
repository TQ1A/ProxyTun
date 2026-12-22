using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace ShotBox.Providers;

static class ProviderHttp
{
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<JsonDocument> GetJsonAsync(string url, string? headerName, string? headerValue, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (headerName != null) req.Headers.TryAddWithoutValidation(headerName, headerValue);
        req.Headers.UserAgent.ParseAdd("ShotBox/1.0");

        string text;
        try
        {
            using var resp = await Client.SendAsync(req, ct);
            text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new Exception("Неверный API-ключ");
            if (resp.StatusCode == (HttpStatusCode)429)
                throw new Exception("Слишком много запросов, подождите минуту");
            if (!resp.IsSuccessStatusCode)
                throw new Exception($"Ошибка провайдера {(int)resp.StatusCode}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new Exception("Провайдер не отвечает"); }
        catch (HttpRequestException) { throw new Exception("Нет связи с провайдером"); }

        try { return JsonDocument.Parse(text); }
        catch (JsonException) { throw new Exception("Неожиданный ответ провайдера"); }
    }

    public static string Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ToString() : "";

    public static long Long(JsonElement el, string name) =>
        long.TryParse(Str(el, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    public static long Unix(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d)
            ? d.ToUnixTimeSeconds() : 0;
}
