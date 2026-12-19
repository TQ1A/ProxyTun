using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace ProxyTun;

/// Один купленный прокси из панели ProxyLine
public record PlProxy(long Id, string Ip, int HttpPort, int SocksPort, string Username, string Password,
                      string Country, DateTimeOffset? Date, DateTimeOffset? DateEnd)
{
    /// Подпись в списке
    public string Label =>
        $"{Ip}   {Country.ToUpperInvariant()}" + (DateEnd is { } d ? $"   до {d.LocalDateTime:dd.MM.yy}" : "");
}

/// Клиент API ProxyLine (https://proxyline.net/api). Лимит API — 50 запросов в минуту.
public static class ProxyLineClient
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<List<PlProxy>> GetActiveAsync(string apiKey)
    {
        // Ключ передаём заголовком API-KEY, а не в адресе — так он не попадёт в логи и историю
        using var req = new HttpRequestMessage(HttpMethod.Get,
            "https://panel.proxyline.net/api/proxies/?status=active&limit=500");
        req.Headers.Add("API-KEY", apiKey);
        req.Headers.UserAgent.ParseAdd("ProxyTun/1.0");

        string text;
        try
        {
            using var resp = await Http.SendAsync(req);
            text = await resp.Content.ReadAsStringAsync();

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new Exception("ProxyLine не принял ключ. Проверьте API-ключ.");
            if (resp.StatusCode == (HttpStatusCode)429)
                throw new Exception("Слишком много запросов к ProxyLine (лимит 50 в минуту). Подождите минуту.");
            if (!resp.IsSuccessStatusCode)
                throw new Exception($"ProxyLine вернул ошибку {(int)resp.StatusCode}. " + Short(text));
        }
        catch (TaskCanceledException) { throw new Exception("ProxyLine не отвечает (тайм-аут)."); }
        catch (HttpRequestException) { throw new Exception("Нет связи с panel.proxyline.net."); }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch { throw new Exception("ProxyLine вернул неожиданный ответ."); }

        using (doc)
        {
            var root = doc.RootElement;
            JsonElement items;
            if (root.ValueKind == JsonValueKind.Array) items = root;
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var r)
                     && r.ValueKind == JsonValueKind.Array) items = r;
            else throw new Exception("ProxyLine: " + Short(text));

            var now = DateTimeOffset.Now;
            var list = new List<PlProxy>();
            foreach (var el in items.EnumerateArray())
            {
                var ip = Str(el, "ip");
                var port = Int(el, "port_http");
                var socksPort = Int(el, "port_socks5");
                if (ip.Length == 0 || (port == 0 && socksPort == 0)) continue;

                var user = Str(el, "username");
                if (user.Length == 0) user = Str(el, "user");

                var end = Date(el, "date_end");
                if (end is { } e && e < now) continue;          // уже истёк

                list.Add(new PlProxy(Long(el, "id"), ip, port, socksPort, user, Str(el, "password"),
                                     Str(el, "country"), Date(el, "date"), end));
            }

            // Самый новый (по дате покупки) — первым
            return list.OrderByDescending(p => p.Date ?? DateTimeOffset.MinValue)
                       .ThenByDescending(p => p.DateEnd ?? DateTimeOffset.MinValue).ToList();
        }
    }

    static string Short(string s) => s.Length > 120 ? s[..120] + "…" : s;

    static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";

    static int Int(JsonElement el, string name) => (int)Long(el, name);

    static long Long(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        return long.TryParse(v.ToString(), out var m) ? m : 0;
    }

    static DateTimeOffset? Date(JsonElement el, string name) =>
        DateTimeOffset.TryParse(Str(el, name), out var d) ? d : null;
}
