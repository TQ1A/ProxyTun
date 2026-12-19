using System.Diagnostics;
using System.IO;

namespace ProxyTun;

/// Запускает и останавливает sing-box.exe
public class CoreRunner
{
    Process? _proc;
    public event Action<string>? Log;

    /// Срабатывает только при НЕОЖИДАННОМ завершении ядра (не при нашем Stop/перезапуске)
    public event Action? Exited;

    public bool IsRunning => _proc is { HasExited: false };

    public static string CoreDir => Path.Combine(AppContext.BaseDirectory, "core");
    public static string ExePath => Path.Combine(CoreDir, "sing-box.exe");

    public void Start(string configJson)
    {
        if (!File.Exists(ExePath))
            throw new FileNotFoundException($"Не найден {ExePath}. Положите sing-box.exe (и wintun.dll) в папку core.");

        // Уникальное имя файла: при перезапуске старый процесс не удалит конфиг нового
        var cfgPath = Path.Combine(Path.GetTempPath(), $"proxytun-{Guid.NewGuid():N}.json");
        File.WriteAllText(cfgPath, configJson);

        var psi = new ProcessStartInfo(ExePath, $"run -c \"{cfgPath}\"")
        {
            WorkingDirectory = CoreDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) Log?.Invoke(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Log?.Invoke(e.Data); };
        proc.Exited += (_, _) =>
        {
            try { File.Delete(cfgPath); } catch { }   // в конфиге лежит пароль — не оставляем на диске
            if (ReferenceEquals(_proc, proc)) Exited?.Invoke();
        };

        _proc = proc;
        try
        {
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        catch
        {
            _proc = null;
            try { File.Delete(cfgPath); } catch { }
            throw;
        }
    }

    public void Stop()
    {
        var p = _proc;
        _proc = null;   // после этого событие Exited для него не сработает
        if (p == null) return;
        try
        {
            if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(3000); }
        }
        catch { }
    }
}
