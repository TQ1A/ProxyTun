using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ProxyTun;

/// Записи из всех активных групп
public record Entries(List<string> Domains, List<string> Names, List<string> Paths)
{
    public int Count => Domains.Count + Names.Count + Paths.Count;
}

/// Собирает конфиг sing-box (нужна версия 1.12+).
public static class ConfigBuilder
{
    /// Имя виртуального адаптера. При конфликте приложение само подставляет уникальное имя и пробует ещё раз.
    public static string TunName { get; set; } = "ProxyTun";

    /// Адрес адаптера. При повторной попытке меняется на другую подсеть: 172.16–172.31 часто заняты Hyper-V, WSL и Docker.
    public static string TunAddress { get; set; } = "172.19.0.1/30";

    static readonly char[] DomainSeparators = { '\n', '\r', ',', ';', ' ', '\t' };

    /// Приводит ввод пользователя к списку доменов: убирает схему, путь, порт, "www." и "*."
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

    /// Строки с путями к .exe (пути могут содержать пробелы, поэтому делим только по строкам)
    public static List<string> ParseApps(string raw)
    {
        var result = new List<string>();
        foreach (var line in (raw ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Trim().Trim('"');
            if (p.Length > 0 && !result.Contains(p, StringComparer.OrdinalIgnoreCase)) result.Add(p);
        }
        return result;
    }

    /// Объединяет записи всех включённых групп
    public static Entries GetEntries(ProxySettings s)
    {
        var domains = new List<string>();
        var apps = new List<string>();
        foreach (var g in s.Groups.Where(g => g.Enabled))
        {
            foreach (var d in ParseDomains(g.Domains))
                if (!domains.Contains(d)) domains.Add(d);
            foreach (var a in ParseApps(g.Apps))
                if (!apps.Contains(a, StringComparer.OrdinalIgnoreCase)) apps.Add(a);
        }
        var paths = apps.Where(a => a.Contains('\\') || a.Contains(':')).ToList();
        // Имя процесса: из полного пути или то, что ввели как есть (например chrome.exe)
        var names = apps.Select(a => Path.GetFileName(a)).Where(n => !string.IsNullOrEmpty(n))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new Entries(domains, names, paths);
    }

    static JsonArray Arr(IEnumerable<string> items) =>
        new(items.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());

    public static string Build(ProxySettings s, ProxyServer server)
    {
        var e = GetEntries(s);
        bool socks = server.Type == "socks5";
        bool whitelist = s.WhitelistMode;
        bool udp = s.UdpEnabled;

        // ---- Прокси ----
        var proxy = new JsonObject
        {
            ["type"] = socks ? "socks" : "http",
            ["tag"] = "proxy",
            ["server"] = server.Host,
            ["server_port"] = server.Port
        };
        if (socks) proxy["version"] = "5";   // UDP через SOCKS5 (UDP ASSOCIATE) sing-box включает сам
        if (!string.IsNullOrEmpty(server.Username))
        {
            proxy["username"] = server.Username;
            proxy["password"] = server.GetPassword();
        }

        // Условия совпадения. Фабрики, т.к. один узел JSON нельзя вставить в два места
        var matches = new List<Func<JsonObject>>();
        if (e.Domains.Count > 0) matches.Add(() => new JsonObject { ["domain_suffix"] = Arr(e.Domains) });
        if (e.Names.Count > 0) matches.Add(() => new JsonObject { ["process_name"] = Arr(e.Names) });
        if (e.Paths.Count > 0) matches.Add(() => new JsonObject { ["process_path"] = Arr(e.Paths) });

        // ---- DNS ----
        // Чёрный список: всё резолвится через прокси, записи списка — напрямую.
        // Белый список: всё резолвится напрямую, записи списка — через прокси.
        // Сам ProxyTun всегда ходит напрямую: проверка сервера и запросы к ProxyLine не должны зависеть от туннеля
        var ownName = Path.GetFileName(Environment.ProcessPath ?? "");
        bool hasOwn = ownName.Length > 0 && !ownName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase);

        var dnsRules = new JsonArray
        {
            // Панель ProxyLine всегда напрямую: если купленный прокси истёк, новый всё равно нужно получить
            new JsonObject { ["domain_suffix"] = Arr(new[] { "proxyline.net" }), ["server"] = "local" }
        };
        if (hasOwn)
            dnsRules.Add(new JsonObject { ["process_name"] = Arr(new[] { ownName }), ["server"] = "local" });
        foreach (var m in matches)
        {
            var r = m();
            r["server"] = whitelist ? "remote" : "local";
            dnsRules.Add(r);
        }

        var dns = new JsonObject
        {
            ["servers"] = new JsonArray
            {
                new JsonObject { ["tag"] = "remote", ["type"] = "tcp", ["server"] = "8.8.8.8", ["detour"] = "proxy" },
                new JsonObject { ["tag"] = "local", ["type"] = "local" }
            },
            ["rules"] = dnsRules,
            ["final"] = whitelist ? "local" : "remote",
            ["strategy"] = "ipv4_only"
        };

        // ---- Маршрутизация. Порядок правил важен ----
        var rules = new JsonArray
        {
            new JsonObject { ["action"] = "sniff" },
            new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new JsonObject { ["domain_suffix"] = Arr(new[] { "proxyline.net" }), ["outbound"] = "direct" }
        };
        if (hasOwn) rules.Add(new JsonObject { ["process_name"] = Arr(new[] { ownName }), ["outbound"] = "direct" });

        if (!whitelist)
        {
            // ЧЁРНЫЙ список: записи идут напрямую, всё остальное — через прокси
            foreach (var m in matches)
            {
                var r = m();
                r["outbound"] = "direct";
                rules.Add(r);
            }
            rules.Add(new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" });

            // UDP: выключен — блокируем; включён — через SOCKS5 сам пойдёт в прокси,
            // а HTTP-прокси UDP не умеет, поэтому он уходит напрямую (виден ваш IP)
            if (!udp) rules.Add(new JsonObject { ["network"] = "udp", ["action"] = "reject" });
            else if (!socks) rules.Add(new JsonObject { ["network"] = "udp", ["outbound"] = "direct" });
        }
        else
        {
            // БЕЛЫЙ список: через прокси идут только записи, всё остальное — напрямую
            rules.Add(new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" });
            foreach (var m in matches)
            {
                if (!udp)
                {
                    var r = m(); r["network"] = "udp"; r["action"] = "reject"; rules.Add(r);
                }
                else if (!socks)
                {
                    var r = m(); r["network"] = "udp"; r["outbound"] = "direct"; rules.Add(r);
                }
                var p = m();
                p["outbound"] = "proxy";
                rules.Add(p);
            }
        }

        var cfg = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = s.LogDebug ? "debug" : "info", ["timestamp"] = true },
            ["dns"] = dns,
            ["inbounds"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "tun",
                    ["tag"] = "tun-in",
                    ["address"] = new JsonArray(TunAddress),
                    ["auto_route"] = true,
                    ["strict_route"] = true,
                    // Своё имя адаптера: не пересекается с другими экземплярами sing-box (у них имя по умолчанию).
                    // Параметр stack убран: в sing-box 1.15 он устарел, а новый встроенный стек лучше прежних.
                    ["interface_name"] = TunName
                }
            },
            ["outbounds"] = new JsonArray
            {
                proxy,
                new JsonObject { ["type"] = "direct", ["tag"] = "direct" }
            },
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
