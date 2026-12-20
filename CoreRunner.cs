using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ProxyTun;

/// Запускает и останавливает sing-box.exe
public class CoreRunner
{
    static readonly Regex Ansi = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    Process? _proc;
    readonly object _logLock = new();
    readonly Queue<string> _last = new();

    public event Action<string>? Log;

    /// Срабатывает только при НЕОЖИДАННОМ завершении ядра (не при нашем Stop/перезапуске)
    public event Action? Exited;

    public bool IsRunning => _proc is { HasExited: false };

    public static string CoreDir => Path.Combine(AppContext.BaseDirectory, "core");
    public static string ExePath => Path.Combine(CoreDir, "sing-box.exe");

    /// Есть ли в последних строках журнала ядра один из фрагментов (для распознавания известных ошибок)
    public bool LastLogContains(params string[] parts)
    {
        lock (_logLock)
        {
            var text = string.Join("\n", _last);
            return parts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
        }
    }

    void AddLog(string raw)
    {
        var line = Ansi.Replace(raw, "");   // цветовые коды консоли в окне журнала не нужны
        lock (_logLock)
        {
            _last.Enqueue(line);
            while (_last.Count > 60) _last.Dequeue();
        }
        Log?.Invoke(line);
    }

    /// Убивает «осиротевшие» sing-box.exe из нашей папки: такой процесс держит виртуальный адаптер,
    /// и новый запуск падает с ошибкой «create adapter … already exists».
    static void KillStale()
    {
        foreach (var p in Process.GetProcessesByName("sing-box"))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, ExePath, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
                }
            }
            catch { /* нет доступа или процесс уже завершился */ }
            finally { p.Dispose(); }
        }
    }

    public void Start(string configJson)
    {
        if (!File.Exists(ExePath))
            throw new FileNotFoundException($"Не найден {ExePath}. Положите sing-box.exe (и wintun.dll) в папку core.");

        KillStale();
        lock (_logLock) _last.Clear();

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
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) AddLog(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) AddLog(e.Data); };
        proc.Exited += (_, _) =>
        {
            try { File.Delete(cfgPath); } catch { }   // в конфиге лежит пароль — не оставляем на диске
            if (ReferenceEquals(_proc, proc)) Exited?.Invoke();
        };

        _proc = proc;
        try
        {
            proc.Start();
            ChildJob.Assign(proc);   // если ProxyTun закроется аварийно, sing-box завершится вместе с ним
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

/// Job Object Windows: дочерние процессы автоматически убиваются, когда закрывается наш процесс
static class ChildJob
{
    static readonly IntPtr Job = Create();

    static IntPtr Create()
    {
        try
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = 0x2000;   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            int len = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                SetInformationJobObject(job, 9, ptr, (uint)len);   // JobObjectExtendedLimitInformation
            }
            finally { Marshal.FreeHGlobal(ptr); }
            return job;
        }
        catch { return IntPtr.Zero; }
    }

    public static void Assign(Process p)
    {
        if (Job == IntPtr.Zero) return;
        try { AssignProcessToJobObject(Job, p.Handle); } catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);

    [DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
