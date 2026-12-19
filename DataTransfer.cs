using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProxyTun;

public record ExportOptions(bool Servers, bool Lists, bool ApiKey);

public class ServerDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "http";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public long PlId { get; set; }
}

public class ExportPayload
{
    public int V { get; set; } = 1;
    public List<ServerDto>? Servers { get; set; }
    public bool? WhitelistMode { get; set; }
    public List<ListGroup>? Groups { get; set; }
    public string? ApiKey { get; set; }
}

/// Экспорт и импорт в виде одной строки Base64.
/// ВАЖНО: Base64 — это кодировка, а не шифрование. Пароли серверов и API-ключ внутри лежат в читаемом виде.
public static class DataTransfer
{
    const string Prefix = "PROXYTUN1:";

    public static string Export(IEnumerable<ProxyServer> servers, IEnumerable<ListGroup> groups,
                                bool whitelist, string apiKey, ExportOptions o)
    {
        var p = new ExportPayload();
        if (o.Servers)
            p.Servers = servers.Select(s => new ServerDto
            {
                Id = s.Id, Name = s.Name, Type = s.Type, Host = s.Host, Port = s.Port,
                Username = s.Username, Password = s.GetPassword(), PlId = s.PlId
            }).ToList();
        if (o.Lists)
        {
            p.Groups = groups.Select(g => new ListGroup
                { Id = g.Id, Name = g.Name, Enabled = g.Enabled, Domains = g.Domains, Apps = g.Apps }).ToList();
            p.WhitelistMode = whitelist;
        }
        if (o.ApiKey && apiKey.Length > 0) p.ApiKey = apiKey;

        var json = JsonSerializer.Serialize(p, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
        return Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    public static ExportPayload Parse(string text)
    {
        var t = new string((text ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (t.StartsWith(Prefix)) t = t[Prefix.Length..];
        if (t.Length == 0) throw new FormatException("Поле данных пустое.");

        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(t));
            var p = JsonSerializer.Deserialize<ExportPayload>(json);
            if (p == null || p.V < 1) throw new FormatException();
            return p;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            throw new FormatException("Это не похоже на данные ProxyTun.");
        }
    }
}
