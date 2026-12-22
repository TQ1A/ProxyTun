namespace ShotBox.Core;

public sealed class AppSettings : ObservableObject
{
    bool whitelistMode, providerAuto, autostart = true, autoConnect = true, minimizeToTray = true, udp = true, logDebug;
    string activeServerId = "";

    public List<ProxyServer> Servers { get; set; } = new();
    public List<ListGroup> Groups { get; set; } = new();
    public Dictionary<string, string> ProviderKeysEnc { get; set; } = new();
    public int SettingsVersion { get; set; }

    public string ActiveServerId { get => activeServerId; set => Set(ref activeServerId, value ?? ""); }
    public bool WhitelistMode { get => whitelistMode; set => Set(ref whitelistMode, value); }
    public bool ProviderAuto { get => providerAuto; set => Set(ref providerAuto, value); }
    public bool AutostartWithSystem { get => autostart; set => Set(ref autostart, value); }
    public bool AutoConnectOnStart { get => autoConnect; set => Set(ref autoConnect, value); }
    public bool MinimizeToTray { get => minimizeToTray; set => Set(ref minimizeToTray, value); }
    public bool UdpEnabled { get => udp; set => Set(ref udp, value); }
    public bool LogDebug { get => logDebug; set => Set(ref logDebug, value); }
}
