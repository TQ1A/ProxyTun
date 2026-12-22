using System.Text.RegularExpressions;

namespace ShotBox.Core;

public sealed class LogFormatter
{
    static readonly Regex Stamped = new(
        @"^\+\d{4} \d{4}-\d{2}-\d{2} (?<t>\d{2}:\d{2}:\d{2}) (?<lvl>[A-Z]+)\s+(?:\[\d+ [^\]]+\]\s+)?(?<msg>.*)$",
        RegexOptions.Compiled);
    static readonly Regex Bare = new(@"^(?<lvl>[A-Z]+)\[\d+\]\s+(?<msg>.*)$", RegexOptions.Compiled);
    static readonly Regex Digits = new(@"[0-9a-fA-F:.]{3,}", RegexOptions.Compiled);

    string lastKey = "";

    public string? Format(string raw, bool verbose)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string time = DateTime.Now.ToString("HH:mm:ss"), level, msg;
        var m = Stamped.Match(raw);
        if (m.Success) { time = m.Groups["t"].Value; level = m.Groups["lvl"].Value; msg = m.Groups["msg"].Value; }
        else
        {
            m = Bare.Match(raw);
            if (!m.Success) return verbose ? raw : null;
            level = m.Groups["lvl"].Value;
            msg = m.Groups["msg"].Value;
        }

        if (verbose) return $"{time}  {msg}";

        var text = Simplify(level, msg);
        if (text == null) return null;

        var key = Digits.Replace(text, "#");
        if (key == lastKey) return null;
        lastKey = key;
        return $"{time}  {text}";
    }

    static string? Simplify(string level, string msg)
    {
        if (msg.Contains("deprecated", StringComparison.OrdinalIgnoreCase)) return null;
        if (msg.Contains("take too much time")) return null;

        if (msg.Contains("create adapter") || msg.Contains("configure tun interface"))
            return "Не удалось создать сетевой адаптер";
        if (msg.Contains("i/o timeout") || msg.Contains("did not properly respond") || msg.Contains("connection timed out"))
            return "Сервер не отвечает";
        if (msg.Contains("connection refused") || msg.Contains("actively refused"))
            return "Сервер отклонил соединение";
        if (msg.Contains("context deadline exceeded"))
            return "Превышено время ожидания";
        if (msg.Contains("authentication failed") || msg.Contains("407") || msg.Contains("username/password"))
            return "Неверный логин или пароль";
        if (msg.StartsWith("sing-box started")) return "Ядро запущено";

        if (level is "ERROR" or "FATAL" or "PANIC")
            return msg.Length > 140 ? msg[..140] + "…" : msg;
        return null;
    }
}
