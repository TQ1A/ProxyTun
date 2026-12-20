using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProxyTun;

/// Шифрование секретов через DPAPI (привязано к пользователю Windows)
public static class Secrets
{
    public static string Protect(string plain) =>
        string.IsNullOrEmpty(plain) ? "" : Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));

    public static string Unprotect(string enc)
    {
        if (string.IsNullOrEmpty(enc)) return "";
        try
        {
            var raw = ProtectedData.Unprotect(Convert.FromBase64String(enc), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch { return ""; }
    }
}

/// Один прокси-сервер в списке
public class ProxyServer : INotifyPropertyChanged
{
    string _name = "", _type = "http", _host = "";
    int _port = 8080;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set { _name = value; Raise(nameof(Name), nameof(Display)); } }
    /// "http" или "socks5"
    public string Type { get => _type; set { _type = value; Raise(nameof(Type), nameof(TypeLabel)); } }
    public string Host { get => _host; set { _host = value; Raise(nameof(Host), nameof(Display)); } }
    public int Port { get => _port; set { _port = value; Raise(nameof(Port), nameof(Display)); } }
    public string Username { get; set; } = "";
    public string PasswordEnc { get; set; } = "";
    /// Номер прокси в ProxyLine (0 — добавлен вручную)
    public long PlId { get; set; }

    [JsonIgnore] public string TypeLabel => Type == "socks5" ? "SOCKS5" : "HTTP";
    [JsonIgnore] public string Display =>
        !string.IsNullOrWhiteSpace(Name) ? Name : Host.Length == 0 ? "Новый сервер" : $"{Host}:{Port}";

    public string GetPassword() => Secrets.Unprotect(PasswordEnc);
    public void SetPassword(string pass) => PasswordEnc = Secrets.Protect(pass);

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

/// Группа списков: набор сайтов и программ, которую можно включать и выключать целиком
public class ListGroup : INotifyPropertyChanged
{
    string _name = "";
    bool _enabled = true;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set { _name = value; Raise(nameof(Name)); } }
    public bool Enabled { get => _enabled; set { _enabled = value; Raise(nameof(Enabled)); } }
    public string Domains { get; set; } = "";
    public string Apps { get; set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// Настройки приложения. Пароли и API-ключ на диске хранятся зашифрованными через DPAPI.
public class ProxySettings
{
    // Серверы
    public List<ProxyServer> Servers { get; set; } = new();
    public string ActiveServerId { get; set; } = "";

    // Списки
    public bool WhitelistMode { get; set; }
    public List<ListGroup> Groups { get; set; } = new();

    // ProxyLine
    public string ProxyLineKeyEnc { get; set; } = "";
    public bool ProxyLineAuto { get; set; }
    public long ProxyLineSelectedId { get; set; }

    // Настройки приложения — по умолчанию всё включено
    public bool AutostartWithSystem { get; set; } = true;
    public bool AutoConnectOnStart { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool UdpEnabled { get; set; } = true;
    /// Подробный журнал sing-box (для диагностики)
    public bool LogDebug { get; set; }

    /// Версия формата настроек (нужна для однократных переносов)
    public int SettingsVersion { get; set; }

    // Устаревшие поля (до появления списка серверов и групп) — только для переноса
    public string Host { get; set; } = "";
    public int Port { get; set; } = 8080;
    public string Username { get; set; } = "";
    public string PasswordEnc { get; set; } = "";
    public string ProxyType { get; set; } = "http";
    public string ExcludedDomains { get; set; } = "";
    public string ExcludedApps { get; set; } = "";

    public string GetApiKey() => Secrets.Unprotect(ProxyLineKeyEnc);
    public void SetApiKey(string key) => ProxyLineKeyEnc = Secrets.Protect(key);

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ProxyTun", "settings.json");

    public static ProxySettings Load()
    {
        ProxySettings s;
        try { s = JsonSerializer.Deserialize<ProxySettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { s = new(); }

        // Старый единственный сервер -> список серверов
        if (s.Servers.Count == 0 && !string.IsNullOrWhiteSpace(s.Host))
        {
            var srv = new ProxyServer
            {
                Type = s.ProxyType == "socks5" ? "socks5" : "http",
                Host = s.Host, Port = s.Port, Username = s.Username, PasswordEnc = s.PasswordEnc
            };
            s.Servers.Add(srv);
            s.ActiveServerId = srv.Id;
        }
        s.Host = ""; s.Username = ""; s.PasswordEnc = "";
        if (s.Servers.Count == 0) s.Servers.Add(new ProxyServer());   // пустая заготовка, чтобы сразу можно было вводить

        // Старые исключения -> первая группа
        if (s.Groups.Count == 0)
        {
            s.Groups.Add(new ListGroup { Name = "Основной", Domains = s.ExcludedDomains, Apps = s.ExcludedApps });
            s.ExcludedDomains = "";
            s.ExcludedApps = "";
        }

        // Версия 2: «Пропускать UDP-трафик» теперь включён по умолчанию — включаем один раз и у существующих пользователей
        if (s.SettingsVersion < 2)
        {
            s.UdpEnabled = true;
            s.SettingsVersion = 2;
        }
        return s;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }
}
