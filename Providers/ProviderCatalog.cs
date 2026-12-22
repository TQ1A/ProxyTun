namespace ShotBox.Providers;

public static class ProviderCatalog
{
    public static IReadOnlyList<IProxyProvider> All { get; } = new IProxyProvider[]
    {
        new ProxyLineProvider(),
        new Proxy6Provider(),
        new WebshareProvider()
    };

    public static IEnumerable<string> Domains => All.SelectMany(p => p.Domains).Distinct();

    public static IProxyProvider? Find(string id) => All.FirstOrDefault(p => p.Id == id);
}
