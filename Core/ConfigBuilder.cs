using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ShotBox.Core;

public sealed record ConfigInput(
    ProxyServer Server,
    IReadOnlyList<ListGroup> Groups,
    bool Whitelist,
    bool Udp,
    bool Debug,
    string TunName,
    string TunAddress);

public sealed record Entries(List<string> Domains, List<string> Names, List<string> Paths)
{
    public int Count => Domains.Count + Names.Count + Paths.Count;
}

public static class ConfigBuilder
{
    static readonly char[] DomainSeparators = { '\n', '\r', ',', ';', ' ', '\t' };
    static readonly Regex PackageName = new(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$", RegexOptions.Compiled);

    public static List<string> ParseDomains(string raw)
    {
        var result = new List<string>();
        foreach (var token in (raw ?? "").Split(DomainSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var d = token.Trim().ToLowerInvariant();
            var i = d.IndexOf("://", StringComparison.Ordinal);
            if (i >= 0) d = d[(i + 3)..];
            d = d.Split('/')[0].Split(':')[0].TrimStart('*').TrimStart('.');
            if (d.StartsWith("www.")) d = d[4..];
            if (d.Contains('.') && !result.Contains(d)) result.Add(d);
        }
        return result;
    }

    public static List<string> ParseApps(string raw)
    {
        var result = new List<string>();
        foreach (var line in (raw ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Trim().Trim('"');
            if (p.Length == 0 || result.Contains(p, StringComparer.OrdinalIgnoreCase)) continue;
            var isPath = p.Contains('\\') || p.Contains(':');
            var isExe = p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            if (isPath || isExe || !PackageName.IsMatch(p)) result.Add(p);
        }
        return result;
    }

    public static Entries GetEntries(IEnumerable<ListGroup> groups)
    {
        var domains = new List<string>();
        var apps = new List<string>();
        foreach (var g in groups.Where(g => g.Enabled))
        {
            foreach (var d in ParseDomains(g.Domains))
                if (!domains.Contains(d)) domains.Add(d);
            foreach (var a in ParseApps(g.Apps))
                if (!apps.Contains(a, StringComparer.OrdinalIgnoreCase)) apps.Add(a);
        }
        var paths = apps.Where(a => a.Contains('\\') || a.Contains(':')).ToList();
        var names = apps.Select(FileName).Where(n => n.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new Entries(domains, names, paths);
    }

    static string FileName(string path) => path[(path.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];

    static JsonArray Arr(IEnumerable<string> items) =>
        new(items.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());

    static JsonObject Rule(string key, IEnumerable<string> values, string field, string value) =>
        new() { [key] = Arr(values), [field] = value };

    public static string Build(ConfigInput c)
    {
        var e = GetEntries(c.Groups);
        var server = c.Server;
        bool whitelist = c.Whitelist;
        // оба порта: TCP идёт через HTTP, UDP через SOCKS5
        bool http = server.HttpPort > 0;
        bool socks = server.SocksPort > 0;
        bool both = http && socks;

        JsonObject Outbound(string tag, bool asSocks, int port)
        {
            var o = new JsonObject
            {
                ["type"] = asSocks ? "socks" : "http",
                ["tag"] = tag,
                ["server"] = server.Host,
                ["server_port"] = port
            };
            if (asSocks) o["version"] = "5";
            if (server.Username.Length > 0)
            {
                o["username"] = server.Username;
                o["password"] = server.Password;
            }
            return o;
        }

        var proxy = http
            ? Outbound("proxy", false, server.HttpPort)
            : Outbound("proxy", true, server.SocksPort);

        var matches = new List<Func<JsonObject>>();
        if (e.Domains.Count > 0) matches.Add(() => new JsonObject { ["domain_suffix"] = Arr(e.Domains) });
        if (e.Names.Count > 0) matches.Add(() => new JsonObject { ["process_name"] = Arr(e.Names) });
        if (e.Paths.Count > 0) matches.Add(() => new JsonObject { ["process_path"] = Arr(e.Paths) });

        var ownName = Path.GetFileName(Environment.ProcessPath ?? "");
        bool hasOwn = ownName.Length > 0 && !ownName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase);
        var providerDomains = Providers.ProviderCatalog.Domains;

        var dnsRules = new JsonArray { Rule("domain_suffix", providerDomains, "server", "local") };
        if (hasOwn) dnsRules.Add(Rule("process_name", new[] { ownName }, "server", "local"));
        foreach (var m in matches)
        {
            var r = m();
            r["server"] = whitelist ? "public" : "local";
            dnsRules.Add(r);
        }

        var dns = new JsonObject
        {
            ["servers"] = new JsonArray
            {
                new JsonObject { ["tag"] = "local", ["type"] = "local" },
                new JsonObject { ["tag"] = "public", ["type"] = "https", ["server"] = "8.8.8.8", ["detour"] = "proxy", ["connect_timeout"] = "3s" }
            },
            ["rules"] = dnsRules,
            ["final"] = whitelist ? "local" : "public",
            ["strategy"] = "ipv4_only"
        };

        var rules = new JsonArray
        {
            new JsonObject { ["port"] = 53, ["action"] = "hijack-dns" },
            new JsonObject { ["action"] = "sniff" },
            new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            Rule("domain_suffix", providerDomains, "outbound", "direct")
        };
        if (hasOwn) rules.Add(Rule("process_name", new[] { ownName }, "outbound", "direct"));

        var quicReject = () => new JsonObject { ["network"] = "udp", ["port"] = 443, ["action"] = "reject" };

        if (!whitelist)
        {
            foreach (var m in matches)
            {
                var r = m();
                r["outbound"] = "direct";
                rules.Add(r);
            }
            rules.Add(new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" });
            rules.Add(quicReject());
            if (!c.Udp) rules.Add(new JsonObject { ["network"] = "udp", ["action"] = "reject" });
            else if (!socks) rules.Add(new JsonObject { ["network"] = "udp", ["outbound"] = "direct" });
            else if (both) rules.Add(new JsonObject { ["network"] = "udp", ["outbound"] = "proxy-udp" });
        }
        else
        {
            rules.Add(new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" });
            foreach (var m in matches)
            {
                var quic = m();
                quic["network"] = "udp";
                quic["port"] = 443;
                quic["action"] = "reject";
                rules.Add(quic);

                if (!c.Udp)
                {
                    var r = m(); r["network"] = "udp"; r["action"] = "reject"; rules.Add(r);
                }
                else if (!socks)
                {
                    var r = m(); r["network"] = "udp"; r["outbound"] = "direct"; rules.Add(r);
                }
                else if (both)
                {
                    var r = m(); r["network"] = "udp"; r["outbound"] = "proxy-udp"; rules.Add(r);
                }
                var p = m();
                p["outbound"] = "proxy";
                rules.Add(p);
            }
        }

        var outbounds = new JsonArray
        {
            proxy,
            new JsonObject { ["type"] = "direct", ["tag"] = "direct" }
        };
        if (both && c.Udp) outbounds.Add(Outbound("proxy-udp", true, server.SocksPort));

        var cfg = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = c.Debug ? "debug" : "info", ["timestamp"] = true },
            ["dns"] = dns,
            ["inbounds"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "tun",
                    ["tag"] = "tun-in",
                    ["address"] = new JsonArray(c.TunAddress),
                    ["auto_route"] = true,
                    ["strict_route"] = true,
                    ["interface_name"] = c.TunName
                }
            },
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject
            {
                ["auto_detect_interface"] = true,
                ["default_domain_resolver"] = "local",
                ["rules"] = rules,
                ["final"] = whitelist ? "direct" : "proxy"
            }
        };

        return cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
