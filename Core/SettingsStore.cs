using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace ShotBox.Core;

public sealed class SettingsStore
{
    const int Version = 4;
    const int SettleMs = 1200;

    readonly SynchronizationContext? ui = SynchronizationContext.Current;
    readonly Timer timer;
    readonly object gate = new();

    public AppSettings Settings { get; }
    public ObservableCollection<ProxyServer> Servers { get; }
    public ObservableCollection<ListGroup> Groups { get; }

    public event Action? Settled;

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShotBox");
    static string FilePath => Path.Combine(Dir, "settings.json");

    SettingsStore(AppSettings settings)
    {
        Settings = settings;
        Servers = new ObservableCollection<ProxyServer>(settings.Servers);
        Groups = new ObservableCollection<ListGroup>(settings.Groups);
        timer = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);

        Settings.PropertyChanged += (_, _) => Touch();
        Watch(Servers);
        Watch(Groups);
    }

    public static SettingsStore Load()
    {
        var path = File.Exists(FilePath) ? FilePath : null;
        AppSettings s;
        try
        {
            s = path == null ? new AppSettings() : JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new();
        }
        catch { s = new AppSettings(); }
        Normalize(s);
        return new SettingsStore(s);
    }

    static void Normalize(AppSettings s)
    {
        if (s.Servers.Count == 0) s.Servers.Add(new ProxyServer());
        if (s.Groups.Count == 0) s.Groups.Add(new ListGroup { Name = "Основной" });
        foreach (var server in s.Servers) server.Migrate();
        s.SettingsVersion = Version;
    }

    void Watch<T>(ObservableCollection<T> items) where T : INotifyPropertyChanged
    {
        foreach (var i in items) i.PropertyChanged += OnItemChanged;
        items.CollectionChanged += (_, e) =>
        {
            if (e.OldItems != null) foreach (INotifyPropertyChanged i in e.OldItems) i.PropertyChanged -= OnItemChanged;
            if (e.NewItems != null) foreach (INotifyPropertyChanged i in e.NewItems) i.PropertyChanged += OnItemChanged;
            Touch();
        };
    }

    void OnItemChanged(object? sender, PropertyChangedEventArgs e) => Touch();

    public void Touch() => timer.Change(SettleMs, Timeout.Infinite);

    void Fire()
    {
        void Run()
        {
            try { Save(); } catch { }
            Settled?.Invoke();
        }
        if (ui != null) ui.Post(_ => Run(), null);
        else Run();
    }

    public ProxyServer? ActiveServer
    {
        get => Servers.FirstOrDefault(x => x.Id == Settings.ActiveServerId) ?? Servers.FirstOrDefault();
        set => Settings.ActiveServerId = value?.Id ?? "";
    }

    public string GetKey(string providerId) =>
        Settings.ProviderKeysEnc.TryGetValue(providerId, out var enc) ? Secrets.Unprotect(enc) : "";

    public void SetKey(string providerId, string key)
    {
        key = key.Trim();
        if (key.Length == 0) Settings.ProviderKeysEnc.Remove(providerId);
        else Settings.ProviderKeysEnc[providerId] = Secrets.Protect(key);
        Touch();
    }

    public IEnumerable<string> ProviderIdsWithKeys => Settings.ProviderKeysEnc.Keys.ToList();

    public void Save()
    {
        lock (gate)
        {
            Settings.Servers = Servers.ToList();
            Settings.Groups = Groups.ToList();
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Settings));
        }
    }
}
