using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace ShotBox.Core;

public static class Autostart
{
    const string TaskName = "ShotBox";

    public static (bool Ok, string Message) Enable()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) ||
            Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return (false, "Автозапуск доступен только из собранного ShotBox.exe");

        try
        {
            var user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
            var cmd = SecurityElement.Escape(exe);
            var dir = SecurityElement.Escape(Path.GetDirectoryName(exe) ?? "");

            var xml = $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>ShotBox</Description></RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
      <Delay>PT10S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{cmd}</Command>
      <Arguments>--autostart</Arguments>
      <WorkingDirectory>{dir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";
            var tmp = Path.Combine(Path.GetTempPath(), "shotbox-task.xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            var (code, output) = Run($"/Create /TN \"{TaskName}\" /XML \"{tmp}\" /F");
            try { File.Delete(tmp); } catch { }

            return code == 0 ? (true, "") : (false, $"Не удалось включить автозапуск (код {code}) {Trim(output)}");
        }
        catch (Exception ex)
        {
            return (false, "Не удалось включить автозапуск: " + ex.Message);
        }
    }

    public static (bool Ok, string Message) Disable()
    {
        try
        {
            var (code, output) = RemoveTask(TaskName);
            return code == 0 ? (true, "") : (false, $"Не удалось выключить автозапуск (код {code}) {Trim(output)}");
        }
        catch (Exception ex)
        {
            return (false, "Не удалось выключить автозапуск: " + ex.Message);
        }
    }

    static (int Code, string Output) RemoveTask(string name)
    {
        if (Run($"/Query /TN \"{name}\"").Code != 0) return (0, "");
        return Run($"/Delete /TN \"{name}\" /F");
    }

    static string Trim(string s)
    {
        s = s.Trim();
        return s.Length > 150 ? s[..150] + "…" : s;
    }

    static (int Code, string Output) Run(string args)
    {
        var psi = new ProcessStartInfo("schtasks.exe", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        var text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        return (p.HasExited ? p.ExitCode : -1, text);
    }
}
