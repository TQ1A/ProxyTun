using System.Text.Json;
using static ShotBox.Providers.ProviderHttp;

namespace ShotBox.Providers;

public sealed class ProxyLineProvider : IProxyProvider
{
    public string Id => "proxyline";
    public string Name => "ProxyLine";
    public string[] Domains => new[] { "proxyline.net" };

    public async Task<IReadOnlyList<ProviderProxy>> LoadAsync(string key, CancellationToken ct)
    {
        using var doc = await GetJsonAsync("https://panel.proxyline.net/api/proxies/?status=active&limit=500", "API-KEY", key, ct);
        var root = doc.RootElement;
        JsonElement items;
        if (root.ValueKind == JsonValueKind.Array) items = root;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array) items = r;
        else throw new Exception("Неожиданный ответ провайдера");

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var list = new List<ProviderProxy>();
        foreach (var el in items.EnumerateArray())
        {
            var ip = Str(el, "ip");
            var http = (int)Long(el, "port_http");
            var socks = (int)Long(el, "port_socks5");
            if (ip.Length == 0 || (http == 0 && socks == 0)) continue;

            var end = Unix(Str(el, "date_end"));
            if (end != 0 && end < now) continue;

            var user = Str(el, "username");
            if (user.Length == 0) user = Str(el, "user");
            list.Add(new ProviderProxy(Str(el, "id"), ip, http, socks, user, Str(el, "password"),
                Str(el, "country"), Unix(Str(el, "date")), end));
        }
        return list;
    }
}
