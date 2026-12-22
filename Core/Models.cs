using System.Text.Json.Serialization;

namespace ShotBox.Core;

public sealed class ProxyServer : ObservableObject
{
    string host = "", username = "", country = "";
    int httpPort, socksPort;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProviderId { get; set; } = "";
    public string RemoteId { get; set; } = "";
    public long AddedUnix { get; set; }
    public string PasswordEnc { get; set; } = "";

    // 0 - порт не задан
    public int HttpPort
    {
        get => httpPort;
        set { if (Set(ref httpPort, value)) RaisePorts(nameof(HttpPortText)); }
    }

    public int SocksPort
    {
        get => socksPort;
        set { if (Set(ref socksPort, value)) RaisePorts(nameof(SocksPortText)); }
    }

    [JsonIgnore]
    public string HttpPortText
    {
        get => HttpPort > 0 ? HttpPort.ToString() : "";
        set { if (TryParsePort(value, out var p)) HttpPort = p; }
    }

    [JsonIgnore]
    public string SocksPortText
    {
        get => SocksPort > 0 ? SocksPort.ToString() : "";
        set { if (TryParsePort(value, out var p)) SocksPort = p; }
    }

    static bool TryParsePort(string? text, out int port)
    {
        port = 0;
        if (string.IsNullOrWhiteSpace(text)) return true;
        return int.TryParse(text.Trim(), out port) && port is >= 0 and <= 65535;
    }

    void RaisePorts(string textName)
    {
        Raise(textName);
        Raise(nameof(Display));
    }

    // основной порт: HTTP, если задан, иначе SOCKS5
    [JsonIgnore] public int Port => HttpPort > 0 ? HttpPort : SocksPort;

    // настройки прежнего формата (один порт и тип)
    [JsonPropertyName("Type"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyType { get; set; }

    [JsonPropertyName("Port"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LegacyPort { get; set; }

    public void Migrate()
    {
        if (HttpPort == 0 && SocksPort == 0 && LegacyPort > 0)
        {
            if (LegacyType == "socks5") SocksPort = LegacyPort;
            else HttpPort = LegacyPort;
        }
        LegacyType = null;
        LegacyPort = 0;
    }

    public string Host
    {
        get => host;
        set { if (Set(ref host, value ?? "")) Raise(nameof(Display)); }
    }

    public string Username
    {
        get => username;
        set => Set(ref username, value ?? "");
    }

    public string Country
    {
        get => country;
        set { if (Set(ref country, value ?? "")) Raise(nameof(CountryCode)); }
    }

    [JsonIgnore]
    public string Password
    {
        get => Secrets.Unprotect(PasswordEnc);
        set { PasswordEnc = Secrets.Protect(value ?? ""); Raise(); }
    }

    [JsonIgnore] public bool IsProvider => ProviderId.Length > 0;
    [JsonIgnore] public string CountryCode => country.ToUpperInvariant();
    [JsonIgnore] public string Display => host.Length == 0 ? "—" : $"{host}:{Port}";
    [JsonIgnore] public bool IsValid => host.Length > 0 && Port is >= 1 and <= 65535;
}

public sealed class ListGroup : ObservableObject
{
    string name = "", domains = "", apps = "";
    bool enabled = true;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => name; set => Set(ref name, value ?? ""); }
    public bool Enabled { get => enabled; set => Set(ref enabled, value); }
    public string Domains { get => domains; set => Set(ref domains, value ?? ""); }
    public string Apps { get => apps; set => Set(ref apps, value ?? ""); }
}
