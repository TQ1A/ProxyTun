using System.Text.Json;
using static ShotBox.Providers.ProviderHttp;

namespace ShotBox.Providers;

public sealed class Proxy6Provider : IProxyProvider
{
    public string Id => "proxy6";
    public string Name => "Proxy6";
    public string[] Domains => new[] { "px6.link", "proxy6.net" };

    public async Task<IReadOnlyList<ProviderProxy>> LoadAsync(string key, CancellationToken ct)
    {
        var url = $"https://px6.link/api/{Uri.EscapeDataString(key)}/getproxy?state=active&nokey";
        using var doc = await GetJsonAsync(url, null, null, ct);
        var root = doc.RootElement;

        if (Str(root, "status") == "no")
        {
            var err = Str(root, "error");
            throw new Exception(Str(root, "error_id") is "100" or "110" ? "Неверный API-ключ" : err.Length > 0 ? err : "Ошибка провайдера");
        }

        if (!root.TryGetProperty("list", out var listEl)) return Array.Empty<ProviderProxy>();
        var items = listEl.ValueKind switch
        {
            JsonValueKind.Array => listEl.EnumerateArray().ToList(),
            JsonValueKind.Object => listEl.EnumerateObject().Select(p => p.Value).ToList(),
            _ => new List<JsonElement>()
        };

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var result = new List<ProviderProxy>();
        foreach (var el in items)
        {
            if (Str(el, "active") == "0") continue;
            var host = Str(el, "host");
            if (host.Length == 0) host = Str(el, "ip");
            var port = (int)Long(el, "port");
            if (host.Length == 0 || port == 0) continue;

            var end = Long(el, "unixtime_end");
            if (end == 0) end = Unix(Str(el, "date_end"));
            if (end != 0 && end < now) continue;

            var added = Long(el, "unixtime");
            if (added == 0) added = Unix(Str(el, "date"));

            var socks = Str(el, "type").StartsWith("socks", StringComparison.OrdinalIgnoreCase);
            result.Add(new ProviderProxy(Str(el, "id"), host, socks ? 0 : port, socks ? port : 0,
                Str(el, "user"), Str(el, "pass"), Str(el, "country"), added, end));
        }
        return result;
    }
}
