using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ProxyTun;

public record TestStep(string Name, bool Ok, string Detail);

/// Проверка сервера напрямую, в обход туннеля: показывает, на каком именно шаге ломается соединение.
public static class ProxyTester
{
    const int TimeoutMs = 10000;
    const string TelegramDc = "149.154.167.51";   // один из дата-центров Telegram

    public static async Task<List<TestStep>> RunAsync(ProxyServer s)
    {
        var steps = new List<TestStep>();

        // 1. Просто достучаться до прокси по TCP
        var sw = Stopwatch.StartNew();
        const string n1 = "Подключение к прокси по TCP";
        try
        {
            using var c = new TcpClient();
            await Connect(c, s.Host, s.Port);
            steps.Add(new(n1, true, $"{sw.ElapsedMilliseconds} мс"));
        }
        catch (Exception ex)
        {
            steps.Add(new(n1, false, Msg(ex)));
            return steps;
        }

        // 2. Обычный сайт и 3. Telegram — через прокси
        steps.Add(await Through(s, "example.com", 443, "Соединение с example.com:443 через прокси"));
        steps.Add(await Through(s, TelegramDc, 443, $"Соединение с Telegram ({TelegramDc}:443) через прокси"));

        // 4. Для SOCKS5 — понимает ли сервер UDP
        if (s.Type == "socks5") steps.Add(await UdpAssociate(s));
        return steps;
    }

    public static string Format(List<TestStep> steps)
    {
        var sb = new StringBuilder();
        foreach (var x in steps)
            sb.AppendLine((x.Ok ? "OK       " : "ОШИБКА   ") + x.Name + " — " + x.Detail);

        if (steps.Count == 1 && !steps[0].Ok)
            sb.AppendLine().Append("Прокси недоступен ещё до рукопожатия. Если у вас включён zapret или другой обход на WinDivert, " +
                                   "выключите его на минуту и повторите проверку. Если сразу заработало — исключите IP и порт прокси из фильтра zapret.");
        return sb.ToString().TrimEnd();
    }

    // ---------- шаги ----------

    static async Task<TestStep> Through(ProxyServer s, string host, int port, string name)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var c = new TcpClient();
            await Connect(c, s.Host, s.Port);
            var st = c.GetStream();
            var detail = s.Type == "socks5" ? await Socks5Connect(st, s, host, port) : await HttpConnect(st, s, host, port);
            return new(name, true, $"{detail}, {sw.ElapsedMilliseconds} мс");
        }
        catch (Exception ex) { return new(name, false, Msg(ex)); }
    }

    static async Task<string> HttpConnect(NetworkStream st, ProxyServer s, string host, int port)
    {
        var req = new StringBuilder($"CONNECT {host}:{port} HTTP/1.1\r\nHost: {host}:{port}\r\n");
        if (s.Username.Length > 0)
            req.Append("Proxy-Authorization: Basic " +
                       Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.Username}:{s.GetPassword()}")) + "\r\n");
        req.Append("\r\n");
        await st.WriteAsync(Encoding.ASCII.GetBytes(req.ToString()));

        var buf = new byte[1024];
        int n = await ReadSome(st, buf);
        var line = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0];
        if (!line.Contains(" 200")) throw new Exception("прокси ответил: " + line);
        return "прокси ответил: " + line;
    }

    /// Приветствие и авторизация SOCKS5
    static async Task Socks5Handshake(NetworkStream st, ProxyServer s)
    {
        bool auth = s.Username.Length > 0;
        await st.WriteAsync(auth ? new byte[] { 5, 2, 0, 2 } : new byte[] { 5, 1, 0 });

        var r = new byte[2];
        await ReadFull(st, r);
        if (r[0] != 5) throw new Exception($"это не SOCKS5-сервер (ответ 0x{r[0]:X2}) — возможно, указан порт HTTP-прокси");
        if (r[1] == 0xFF) throw new Exception("сервер не принимает ни один из способов авторизации");

        if (r[1] == 2)
        {
            var u = Encoding.UTF8.GetBytes(s.Username);
            var p = Encoding.UTF8.GetBytes(s.GetPassword());
            var pkt = new List<byte> { 1, (byte)u.Length };
            pkt.AddRange(u);
            pkt.Add((byte)p.Length);
            pkt.AddRange(p);
            await st.WriteAsync(pkt.ToArray());
            await ReadFull(st, r);
            if (r[1] != 0) throw new Exception("неверный логин или пароль (если IP привязан в панели ProxyLine — проверьте привязку)");
        }
    }

    static async Task<string> Socks5Connect(NetworkStream st, ProxyServer s, string host, int port)
    {
        await Socks5Handshake(st, s);

        var req = new List<byte> { 5, 1, 0 };
        if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
        {
            req.Add(1);
            req.AddRange(ip.GetAddressBytes());
        }
        else
        {
            var h = Encoding.ASCII.GetBytes(host);
            req.Add(3);
            req.Add((byte)h.Length);
            req.AddRange(h);
        }
        req.Add((byte)(port >> 8));
        req.Add((byte)(port & 0xFF));
        await st.WriteAsync(req.ToArray());

        await ReadReply(st);
        return "SOCKS5 принял запрос";
    }

    static async Task<TestStep> UdpAssociate(ProxyServer s)
    {
        const string name = "Поддержка UDP (UDP ASSOCIATE)";
        try
        {
            using var c = new TcpClient();
            await Connect(c, s.Host, s.Port);
            var st = c.GetStream();
            await Socks5Handshake(st, s);
            await st.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 });
            await ReadReply(st);
            return new(name, true, "сервер согласен передавать UDP (работоспособность релея это не гарантирует)");
        }
        catch (Exception ex) { return new(name, false, Msg(ex)); }
    }

    /// Читает ответ SOCKS5 на запрос; бросает исключение, если код ответа не «успех»
    static async Task ReadReply(NetworkStream st)
    {
        var head = new byte[4];
        await ReadFull(st, head);
        if (head[1] != 0) throw new Exception("SOCKS5 отказал: " + RepText(head[1]));

        int rest = head[3] switch { 1 => 4 + 2, 4 => 16 + 2, 3 => -1, _ => 0 };
        if (rest == -1)
        {
            var len = new byte[1];
            await ReadFull(st, len);
            rest = len[0] + 2;
        }
        if (rest > 0) await ReadFull(st, new byte[rest]);
    }

    static string RepText(byte code) => code switch
    {
        1 => "общий сбой сервера",
        2 => "соединение запрещено правилами сервера",
        3 => "сеть недоступна",
        4 => "хост недоступен",
        5 => "соединение отклонено целевым хостом",
        6 => "истёк TTL",
        7 => "команда не поддерживается (для UDP это значит, что сервер не умеет UDP)",
        8 => "тип адреса не поддерживается",
        _ => $"код 0x{code:X2}"
    };

    // ---------- сеть с тайм-аутами ----------

    static async Task Connect(TcpClient c, string host, int port)
    {
        using var cts = new CancellationTokenSource(TimeoutMs);
        try { await c.ConnectAsync(host, port, cts.Token); }
        catch (OperationCanceledException) { throw new TimeoutException("тайм-аут подключения"); }
    }

    static async Task<int> ReadSome(NetworkStream st, byte[] buf)
    {
        using var cts = new CancellationTokenSource(TimeoutMs);
        try
        {
            int n = await st.ReadAsync(buf, cts.Token);
            if (n == 0) throw new Exception("прокси закрыл соединение, не ответив");
            return n;
        }
        catch (OperationCanceledException) { throw new TimeoutException("прокси не ответил за 10 секунд"); }
    }

    static async Task ReadFull(NetworkStream st, byte[] buf)
    {
        int got = 0;
        while (got < buf.Length)
        {
            using var cts = new CancellationTokenSource(TimeoutMs);
            try
            {
                int n = await st.ReadAsync(buf.AsMemory(got), cts.Token);
                if (n == 0) throw new Exception("сервер закрыл соединение посреди рукопожатия");
                got += n;
            }
            catch (OperationCanceledException) { throw new TimeoutException("сервер не ответил за 10 секунд"); }
        }
    }

    static string Msg(Exception ex)
    {
        var e = ex.GetBaseException();
        return e is SocketException se ? $"{se.SocketErrorCode}: {se.Message}" : e.Message;
    }
}
