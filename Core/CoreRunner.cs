using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ShotBox.Core;

public sealed class CoreRunner
{
    static readonly Regex Ansi = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    Process? proc;
    readonly object lifecycle = new();
    readonly object logLock = new();
    readonly Queue<string> last = new();

    public event Action<string>? Output;
    public event Action? Exited;

    public bool IsRunning => proc is { HasExited: false };

    public static string CoreDir => Path.Combine(AppContext.BaseDirectory, "core");
    public static string ExePath => Path.Combine(CoreDir, "sing-box.exe");

    public bool LastOutputContains(params string[] parts)
    {
        lock (logLock)
        {
            var text = string.Join("\n", last);
            return parts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
        }
    }

    void AddOutput(string raw)
    {
        var line = Ansi.Replace(raw, "");
        lock (logLock)
        {
            last.Enqueue(line);
            while (last.Count > 60) last.Dequeue();
        }
        Output?.Invoke(line);
    }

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
            catch { }
            finally { p.Dispose(); }
        }
    }

    public void Start(string configJson)
    {
        lock (lifecycle)
        {
            if (!File.Exists(ExePath))
                throw new FileNotFoundException($"Не найден {ExePath}. Положите sing-box.exe и wintun.dll в папку core.");

            KillStale();
            lock (logLock) last.Clear();

            var cfgPath = Path.Combine(Path.GetTempPath(), $"shotbox-{Guid.NewGuid():N}.json");
            File.WriteAllText(cfgPath, configJson);

            var psi = new ProcessStartInfo(ExePath, $"run -c \"{cfgPath}\"")
            {
                WorkingDirectory = CoreDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) AddOutput(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) AddOutput(e.Data); };
            p.Exited += (_, _) =>
            {
                try { File.Delete(cfgPath); } catch { }
                if (ReferenceEquals(proc, p)) Exited?.Invoke();
            };

            proc = p;
            try
            {
                p.Start();
                ChildJob.Assign(p);
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }
            catch
            {
                proc = null;
                try { File.Delete(cfgPath); } catch { }
                throw;
            }
        }
    }

    public void Stop()
    {
        var p = Interlocked.Exchange(ref proc, null);
        if (p == null) return;
        lock (lifecycle)
        {
            try
            {
                if (!p.HasExited)
                {
                    if (!(ConsoleSignal.SendCtrlC(p.Id) && p.WaitForExit(5000)))
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000);
                    }
                }
            }
            catch { }
        }
    }
}

static class ConsoleSignal
{
    static readonly object Gate = new();

    public static bool SendCtrlC(int pid)
    {
        lock (Gate)
        {
            try
            {
                FreeConsole();
                if (!AttachConsole((uint)pid)) return false;
                try
                {
                    SetConsoleCtrlHandler(IntPtr.Zero, true);
                    bool ok = GenerateConsoleCtrlEvent(0, 0);
                    Thread.Sleep(200);
                    return ok;
                }
                finally
                {
                    FreeConsole();
                    SetConsoleCtrlHandler(IntPtr.Zero, false);
                }
            }
            catch { return false; }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroupId);
}

static class ChildJob
{
    static readonly IntPtr Job = Create();

    static IntPtr Create()
    {
        try
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = 0x2000;
            int len = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                SetInformationJobObject(job, 9, ptr, (uint)len);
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
