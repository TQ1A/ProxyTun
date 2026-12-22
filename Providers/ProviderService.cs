using ShotBox.Core;

namespace ShotBox.Providers;

public sealed class ProviderService
{
    readonly SettingsStore store;
    readonly Dictionary<string, string> errors = new();
    readonly SemaphoreSlim gate = new(1, 1);

    public event Action? Updated;

    public ProviderService(SettingsStore store) => this.store = store;

    public string Error(string providerId) => errors.TryGetValue(providerId, out var e) ? e : "";

    public ProxyServer? Newest() =>
        store.Servers.Where(s => s.IsProvider && s.IsValid).OrderByDescending(s => s.AddedUnix).FirstOrDefault();

    public async Task<bool> RefreshAsync(string providerId, bool prune, CancellationToken ct = default)
    {
        var provider = ProviderCatalog.Find(providerId);
        if (provider == null) return false;

        var key = store.GetKey(providerId);
        if (key.Length == 0)
        {
            errors.Remove(providerId);
            if (prune) Apply(provider, Array.Empty<ProviderProxy>(), true);
            Updated?.Invoke();
            return true;
        }

        await gate.WaitAsync(ct);
        try
        {
            var list = await provider.LoadAsync(key, ct);
            errors.Remove(providerId);
            Apply(provider, list, prune);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            errors[providerId] = ex.Message;
            return false;
        }
        finally
        {
            gate.Release();
            Updated?.Invoke();
        }
    }

    public async Task<bool> RefreshAllAsync(bool prune, CancellationToken ct = default)
    {
        var ok = true;
        foreach (var id in store.ProviderIdsWithKeys)
            ok &= await RefreshAsync(id, prune, ct);
        return ok;
    }

    void Apply(IProxyProvider provider, IReadOnlyList<ProviderProxy> list, bool prune)
    {
        foreach (var x in list)
        {
            var s = store.Servers.FirstOrDefault(v => v.ProviderId == provider.Id && v.RemoteId == x.RemoteId);
            var isNew = s == null;
            s ??= new ProxyServer { ProviderId = provider.Id, RemoteId = x.RemoteId };

            s.Host = x.Host;
            s.HttpPort = x.HttpPort;
            s.SocksPort = x.SocksPort;
            s.Username = x.Username;
            if (s.Password != x.Password) s.Password = x.Password;
            s.Country = x.Country;
            s.AddedUnix = x.AddedUnix;
            if (isNew) store.Servers.Add(s);
        }

        if (prune)
        {
            var alive = list.Select(x => x.RemoteId).ToHashSet();
            foreach (var s in store.Servers.Where(v => v.ProviderId == provider.Id && !alive.Contains(v.RemoteId)).ToList())
                store.Servers.Remove(s);
        }

        if (store.Servers.Any(s => s.IsProvider))
            foreach (var blank in store.Servers.Where(s => !s.IsProvider && s.Host.Length == 0).ToList())
                store.Servers.Remove(blank);

        if (store.Servers.Count == 0) store.Servers.Add(new ProxyServer());
        if (!store.Servers.Any(s => s.Id == store.Settings.ActiveServerId))
            store.ActiveServer = store.Servers.FirstOrDefault();
    }
}
