using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShotBox.Core;

public sealed record TransferOptions(bool Servers, bool Filters, bool Keys);

public sealed record ImportResult(int Servers, int Groups, int Keys)
{
    public bool Empty => Servers == 0 && Groups == 0 && Keys == 0;
}

public static class DataTransfer
{
    const string Prefix = "SHOTBOX1:";

    sealed class ServerDto
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "http";
        public string Host { get; set; } = "";
        public int Port { get; set; }
        public int HttpPort { get; set; }
        public int SocksPort { get; set; }
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";
    }

    sealed class GroupDto
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public string Domains { get; set; } = "";
        public string Apps { get; set; } = "";
    }

    sealed class Payload
    {
        public int V { get; set; } = 1;
        public List<ServerDto>? Servers { get; set; }
        public bool? WhitelistMode { get; set; }
        public List<GroupDto>? Groups { get; set; }
        public Dictionary<string, string>? Keys { get; set; }
    }

    public static string Export(SettingsStore store, TransferOptions o)
    {
        var p = new Payload();
        if (o.Servers)
            p.Servers = store.Servers.Where(s => !s.IsProvider && s.Host.Length > 0).Select(s => new ServerDto
            {
                Id = s.Id, Type = s.HttpPort > 0 ? "http" : "socks5", Host = s.Host, Port = s.Port,
                HttpPort = s.HttpPort, SocksPort = s.SocksPort, Username = s.Username, Password = s.Password
            }).ToList();
        if (o.Filters)
        {
            p.WhitelistMode = store.Settings.WhitelistMode;
            p.Groups = store.Groups.Select(g => new GroupDto
            {
                Id = g.Id, Name = g.Name, Enabled = g.Enabled, Domains = g.Domains, Apps = g.Apps
            }).ToList();
        }
        if (o.Keys)
        {
            var keys = store.ProviderIdsWithKeys.ToDictionary(id => id, store.GetKey);
            if (keys.Count > 0) p.Keys = keys;
        }

        var json = JsonSerializer.Serialize(p, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
        return Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    static Payload Parse(string text)
    {
        var t = new string((text ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (t.StartsWith(Prefix)) t = t[Prefix.Length..];
        if (t.Length == 0) throw new FormatException("Поле данных пустое");

        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(t));
            var p = JsonSerializer.Deserialize<Payload>(json);
            if (p == null || p.V < 1) throw new FormatException();
            return p;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            throw new FormatException("Неверный формат данных");
        }
    }

    public static ImportResult Import(SettingsStore store, string text, TransferOptions o)
    {
        var p = Parse(text);
        int servers = 0, groups = 0, keys = 0;

        if (o.Servers && p.Servers != null)
        {
            foreach (var dto in p.Servers)
            {
                if (dto.Host.Length == 0) continue;
                int http = dto.HttpPort, socks = dto.SocksPort;
                if (http <= 0 && socks <= 0)
                {
                    var port = dto.Port > 0 ? dto.Port : 8080;
                    if (dto.Type == "socks5") socks = port;
                    else http = port;
                }
                var s = store.Servers.FirstOrDefault(x => dto.Id.Length > 0 && x.Id == dto.Id)
                     ?? store.Servers.FirstOrDefault(x => !x.IsProvider && x.Host == dto.Host
                                                          && x.HttpPort == http && x.SocksPort == socks && x.Username == dto.Username);
                if (s == null)
                {
                    s = new ProxyServer();
                    if (dto.Id.Length > 0) s.Id = dto.Id;
                    store.Servers.Add(s);
                }
                s.Host = dto.Host;
                s.HttpPort = http;
                s.SocksPort = socks;
                s.Username = dto.Username;
                s.Password = dto.Password;
                servers++;
            }
            if (servers > 0)
                foreach (var blank in store.Servers.Where(x => !x.IsProvider && x.Host.Length == 0).ToList())
                    if (store.Servers.Count > 1) store.Servers.Remove(blank);
        }

        if (o.Filters && p.Groups != null)
        {
            foreach (var dto in p.Groups)
            {
                var g = store.Groups.FirstOrDefault(x => dto.Id.Length > 0 && x.Id == dto.Id);
                if (g == null)
                {
                    g = new ListGroup();
                    if (dto.Id.Length > 0) g.Id = dto.Id;
                    store.Groups.Add(g);
                }
                g.Name = dto.Name;
                g.Enabled = dto.Enabled;
                g.Domains = dto.Domains;
                g.Apps = dto.Apps;
                groups++;
            }
            if (p.WhitelistMode is { } wl) store.Settings.WhitelistMode = wl;
        }

        if (o.Keys)
        {
            if (p.Keys != null)
                foreach (var (id, key) in p.Keys)
                    if (key.Length > 0) { store.SetKey(id, key); keys++; }
        }

        return new ImportResult(servers, groups, keys);
    }
}
