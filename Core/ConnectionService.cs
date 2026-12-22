namespace ShotBox.Core;

public sealed class ConnectionService
{
    readonly SettingsStore store;
    readonly CoreRunner core = new();
    readonly LogFormatter formatter = new();
    readonly SynchronizationContext? ui = SynchronizationContext.Current;
    readonly SemaphoreSlim gate = new(1, 1);

    string lastConfig = "";
    string tunName = "ShotBox";
    string tunAddress = "172.19.0.1/30";
    int tunSeq;
    bool retried;
    int timeouts;
    bool timeoutReported;

    public bool IsConnected { get; private set; }

    public event Action<string>? Log;
    public event Action<bool>? ConnectionChanged;
    public event Action<string>? Failed;
    public event Action<string>? Warning;

    public ConnectionService(SettingsStore store)
    {
        this.store = store;
        core.Output += raw => Post(() => Handle(raw));
        core.Exited += () => Post(OnExited);
    }

    void Post(Action action)
    {
        if (ui != null) ui.Post(_ => action(), null);
        else action();
    }

    ConfigInput Input(ProxyServer server) => new(
        server,
        store.Groups.ToList(),
        store.Settings.WhitelistMode,
        store.Settings.UdpEnabled,
        store.Settings.LogDebug,
        tunName,
        tunAddress);

    void NewIdentity()
    {
        tunSeq++;
        tunName = "ShotBox-" + Guid.NewGuid().ToString("N")[..4];
        tunAddress = tunSeq % 2 == 0 ? "172.19.0.1/30" : "198.18.0.1/30";
    }

    public bool WhitelistEmpty =>
        store.Settings.WhitelistMode && ConfigBuilder.GetEntries(store.Groups).Count == 0;

    public string? Start(ProxyServer server)
    {
        if (IsConnected) return null;
        retried = false;
        timeouts = 0;
        timeoutReported = false;
        try
        {
            NewIdentity();
            var cfg = ConfigBuilder.Build(Input(server));
            core.Start(cfg);
            lastConfig = cfg;
            IsConnected = true;
            ConnectionChanged?.Invoke(true);
            CheckSocks(server);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public async Task StopAsync()
    {
        if (!IsConnected && !core.IsRunning) return;
        IsConnected = false;
        ConnectionChanged?.Invoke(false);
        await Task.Run(core.Stop);
    }

    public void StopNow()
    {
        IsConnected = false;
        core.Stop();
    }

    public async Task ApplyChangesAsync()
    {
        if (!IsConnected) return;
        await gate.WaitAsync();
        try
        {
            var server = store.ActiveServer;
            if (server == null || !server.IsValid)
            {
                Failed?.Invoke("Проверьте адрес и порт");
                return;
            }
            if (ConfigBuilder.Build(Input(server)) == lastConfig) return;

            NewIdentity();
            var cfg = ConfigBuilder.Build(Input(server));
            await Task.Run(core.Stop);
            if (!IsConnected) return;

            timeouts = 0;
            timeoutReported = false;
            retried = false;
            core.Start(cfg);
            lastConfig = cfg;
            CheckSocks(server);
        }
        catch (Exception ex)
        {
            IsConnected = false;
            ConnectionChanged?.Invoke(false);
            Failed?.Invoke(ex.Message);
        }
        finally { gate.Release(); }
    }

    // Открытый порт ещё не значит, что SOCKS5 работает: ждём ответ на приветствие
    async void CheckSocks(ProxyServer server)
    {
        // SOCKS5 не задан или не используется
        bool socksForUdp = server.HttpPort > 0;
        if (server.SocksPort <= 0 || (socksForUdp && !store.Settings.UdpEnabled)) return;
        var config = lastConfig;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(server.Host, server.SocksPort, timeout.Token);
            var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { 5, 2, 0, 2 }, timeout.Token);
            var reply = new byte[2];
            await stream.ReadExactlyAsync(reply, timeout.Token);
            if (reply[0] == 5 && reply[1] != 0xFF) return;
        }
        catch { }

        // пока проверяли, пользователь мог отключиться или сменить сервер
        if (IsConnected && config == lastConfig)
            Warning?.Invoke(socksForUdp ? "SOCKS5 не отвечает, UDP может не работать" : "SOCKS5 не отвечает");
    }

    void Handle(string raw)
    {
        var line = formatter.Format(raw, store.Settings.LogDebug);
        if (line != null) Log?.Invoke(line);

        if (!IsConnected || timeoutReported || store.ActiveServer is not { } s) return;
        if (!raw.Contains("i/o timeout") || !raw.Contains($"{s.Host}:")) return;
        if (++timeouts < 6) return;
        timeoutReported = true;
        Warning?.Invoke("Сервер не отвечает");
    }

    async void OnExited()
    {
        if (!IsConnected) return;

        if (!retried && core.LastOutputContains("create adapter", "already exists"))
        {
            retried = true;
            NewIdentity();
            await Task.Delay(1500);
            try
            {
                if (IsConnected && store.ActiveServer is { IsValid: true } s)
                {
                    var cfg = ConfigBuilder.Build(Input(s));
                    core.Start(cfg);
                    lastConfig = cfg;
                    return;
                }
            }
            catch { }
        }

        IsConnected = false;
        ConnectionChanged?.Invoke(false);
        Failed?.Invoke("Ядро остановилось");
    }
}
