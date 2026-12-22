using System.Text.Json;
using static ShotBox.Providers.ProviderHttp;

namespace ShotBox.Providers;

public sealed class WebshareProvider : IProxyProvider
{
    public string Id => "webshare";
    public string Name => "Webshare";
    public string[] Domains => new[] { "webshare.io" };

    public async Task<IReadOnlyList<ProviderProxy>> LoadAsync(string key, CancellationToken ct)
    {
        var result = new List<ProviderProxy>();
        for (var page = 1; page <= 10; page++)
        {
            var url = $"https://proxy.webshare.io/api/v2/proxy/list/?mode=direct&page={page}&page_size=100";
            using var doc = await GetJsonAsync(url, "Authorization", "Token " + key, ct);
            var root = doc.RootElement;
            if (!root.TryGetProperty("results", out var items) || items.ValueKind != JsonValueKind.Array)
                throw new Exception("Неожиданный ответ провайдера");

            foreach (var el in items.EnumerateArray())
            {
                if (el.TryGetProperty("valid", out var v) && v.ValueKind == JsonValueKind.False) continue;
                var host = Str(el, "proxy_address");
                var port = (int)Long(el, "port");
                if (host.Length == 0 || port == 0) continue;
                result.Add(new ProviderProxy(Str(el, "id"), host, port, port, Str(el, "username"),
                    Str(el, "password"), Str(el, "country_code"), Unix(Str(el, "created_at")), 0));
            }

            if (!root.TryGetProperty("next", out var next) || next.ValueKind == JsonValueKind.Null) break;
        }
        return result;
    }
}
