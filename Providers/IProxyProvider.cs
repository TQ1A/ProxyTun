namespace ShotBox.Providers;

public sealed record ProviderProxy(
    string RemoteId,
    string Host,
    int HttpPort,
    int SocksPort,
    string Username,
    string Password,
    string Country,
    long AddedUnix,
    long ExpiresUnix);

public interface IProxyProvider
{
    string Id { get; }
    string Name { get; }
    string[] Domains { get; }
    Task<IReadOnlyList<ProviderProxy>> LoadAsync(string key, CancellationToken ct);
}
