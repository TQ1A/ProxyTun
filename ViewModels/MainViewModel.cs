using System.Windows.Input;
using ShotBox.Core;
using ShotBox.Providers;
using ShotBox.Services;

namespace ShotBox.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    const int MaxLogLines = 200;

    readonly SettingsStore store;
    readonly ConnectionService connection;
    readonly ProviderService providers;
    readonly IPlatform platform;
    readonly ITrayIcon tray;
    readonly SynchronizationContext? ui = SynchronizationContext.Current;
    readonly Queue<string> log = new();
    readonly Timer uptimeTimer;

    DateTime since;
    bool connected;
    bool busy;
    bool exiting;
    bool balloonShown;
    bool logVisible;
    string subText = "";
    bool subIsError;
    string uptime = "";
    string logText = "";

    public MainViewModel(
        SettingsStore store,
        ConnectionService connection,
        ProviderService providers,
        IPlatform platform,
        ITrayIcon tray)
    {
        this.store = store;
        this.connection = connection;
        this.providers = providers;
        this.platform = platform;
        this.tray = tray;

        Connection = new ConnectionViewModel(store);
        Filter = new FilterViewModel(store, platform);
        Provider = new ProviderViewModel(store, providers);
        Settings = new SettingsViewModel(store.Settings);
        Transfer = new TransferViewModel(store, platform);

        ConnectCommand = new AsyncRelayCommand(ToggleAsync);
        ToggleLogCommand = new RelayCommand(() => LogVisible = !LogVisible);
        CopyLogCommand = new RelayCommand(CopyLog);

        uptimeTimer = new Timer(_ => Post(UpdateUptime), null, Timeout.Infinite, Timeout.Infinite);

        connection.ConnectionChanged += OnConnectionChanged;
        connection.Failed += message => ShowSub(message, true);
        connection.Warning += message => ShowSub(message, true);
        connection.Log += AppendLog;
        store.Settled += () => { if (connection.IsConnected) _ = connection.ApplyChangesAsync(); };

        tray.ShowRequested += () => ShowWindowRequested?.Invoke();
        tray.ToggleRequested += () => ConnectCommand.Execute(null);
        tray.ExitRequested += RequestExit;

        ShowSub(DisconnectedText, false);
    }

    public ConnectionViewModel Connection { get; }
    public FilterViewModel Filter { get; }
    public ProviderViewModel Provider { get; }
    public SettingsViewModel Settings { get; }
    public TransferViewModel Transfer { get; }

    public ICommand ConnectCommand { get; }
    public ICommand ToggleLogCommand { get; }
    public ICommand CopyLogCommand { get; }

    public event Action? ShowWindowRequested;
    public event Action? ExitRequested;

    public Func<bool> IsWindowVisible { get; set; } = () => true;
    public bool TrayEnabled => store.Settings.MinimizeToTray;

    public bool IsConnected { get => connected; private set { if (Set(ref connected, value)) { Raise(nameof(StatusText)); Raise(nameof(ConnectText)); } } }
    public bool IsBusy { get => busy; private set => Set(ref busy, value); }
    public string StatusText => connected ? "Подключено" : "Отключено";
    public string ConnectText => connected ? "Отключить" : "Подключить";
    public string SubText { get => subText; private set => Set(ref subText, value); }
    public bool SubIsError { get => subIsError; private set => Set(ref subIsError, value); }
    public string Uptime { get => uptime; private set => Set(ref uptime, value); }
    public bool LogVisible { get => logVisible; set => Set(ref logVisible, value); }
    public string LogText { get => logText; private set => Set(ref logText, value); }

    static string DisconnectedText => "Трафик идёт напрямую";

    void Post(Action action)
    {
        if (ui != null) ui.Post(_ => action(), null);
        else action();
    }

    void ShowSub(string text, bool error)
    {
        SubText = text;
        SubIsError = error;
    }

    void AppendLog(string line)
    {
        log.Enqueue(line);
        while (log.Count > MaxLogLines) log.Dequeue();
        LogText = string.Join("\n", log);
    }

    void CopyLog()
    {
        try { platform.SetClipboard(LogText); }
        catch { }
    }

    void UpdateUptime() => Uptime = connected ? (DateTime.Now - since).ToString(@"hh\:mm\:ss") : "";

    void OnConnectionChanged(bool on)
    {
        IsConnected = on;
        Connection.SetLocked(on);
        tray.SetState(on);

        if (on)
        {
            since = DateTime.Now;
            Uptime = "00:00:00";
            uptimeTimer.Change(1000, 1000);
            var s = store.ActiveServer;
            ShowSub(s == null ? "" : $"{s.CountryCode} {s.Display}".Trim(), false);
        }
        else
        {
            uptimeTimer.Change(Timeout.Infinite, Timeout.Infinite);
            Uptime = "";
            if (!SubIsError) ShowSub(DisconnectedText, false);
        }
    }

    async Task ToggleAsync()
    {
        if (connection.IsConnected)
        {
            await connection.StopAsync();
            ShowSub(DisconnectedText, false);
            return;
        }
        await ConnectAsync(false);
    }

    async Task ConnectAsync(bool auto)
    {
        if (IsBusy || connection.IsConnected) return;
        IsBusy = true;
        try
        {
            if (store.Settings.ProviderAuto && store.ProviderIdsWithKeys.Any())
            {
                ShowSub("Обновляю серверы…", false);
                await providers.RefreshAllAsync(true);
                if (providers.Newest() is { } newest) store.ActiveServer = newest;
            }

            var server = store.ActiveServer;
            if (server is not { IsValid: true }) { Fail("Выберите сервер"); return; }
            if (connection.WhitelistEmpty) { Fail("Белый список пуст"); return; }

            store.Save();
            var error = connection.Start(server);
            if (error != null) { Fail(error); return; }

            if (auto && !IsWindowVisible()) tray.Balloon($"Подключено: {server.Display}");
        }
        finally { IsBusy = false; }
    }

    void Fail(string message)
    {
        ShowSub(message, true);
        if (!IsWindowVisible()) tray.Balloon(message);
    }

    public async Task StartupAsync()
    {
        try
        {
            if (store.Settings.AutostartWithSystem)
                _ = Task.Run(() => Autostart.Enable());

            bool hasKeys = store.ProviderIdsWithKeys.Any();
            bool canConnect = store.ActiveServer is { IsValid: true } || (store.Settings.ProviderAuto && hasKeys);

            if (store.Settings.AutoConnectOnStart && canConnect)
            {
                await ConnectAsync(true);
                return;
            }
            if (hasKeys) await providers.RefreshAllAsync(true);
        }
        catch { }
    }

    public bool ShouldHideOnClose()
    {
        if (exiting || !store.Settings.MinimizeToTray) return false;
        if (!balloonShown)
        {
            balloonShown = true;
            tray.Balloon("ShotBox работает в трее");
        }
        return true;
    }

    public void PrepareExit() => exiting = true;

    public void RequestExit()
    {
        exiting = true;
        ExitRequested?.Invoke();
    }

    public void Shutdown()
    {
        uptimeTimer.Dispose();
        connection.StopNow();
        try { store.Save(); } catch { }
    }
}
