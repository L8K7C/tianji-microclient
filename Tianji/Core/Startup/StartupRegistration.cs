using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Tianji.Core.Startup;

/// <summary>
/// 后台守护的自启注册。两条独立路径互相补位：
/// ① HKCU\...\Run —— 用户级，写入即生效，任务管理器「启动」页可见；
/// ② 计划任务 —— 登录触发、Hidden、失败重试；任务管理器「启动」页关掉不影响它。
/// 名字取中性的 WindowsModulesHelper，改常量即可换名（旧名会在 Apply 时自动清掉）。
/// </summary>
internal static class StartupRegistration
{
    public const string RunValueName = "WindowsModulesHelper";
    public const string TaskName = "WindowsModulesHelper";
    private const string LegacyRunValueName = "TianjiBackgroundGuard";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string ExePath =>
        Environment.ProcessPath is { Length: > 0 } path ? path : Path.Combine(AppContext.BaseDirectory, "Tianji.exe");

    public static string GuardArguments(bool hidden) =>
        hidden ? "--background-guard --hidden" : "--background-guard";

    public static bool RunKeyInstalled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                return key?.GetValue(RunValueName) is string value && value.Length > 0;
            }
            catch { return false; }
        }
    }

    public static bool TaskInstalled => QueryTask() == 0;

    /// <summary>写两条自启路径（enabled=false 时全删）。守护每次起来都调一次，等于自愈。</summary>
    public static void Apply(bool enabled, bool hidden, string? exePath = null, string? arguments = null)
    {
        if (!enabled) { RemoveAll(); return; }
        string exe = string.IsNullOrWhiteSpace(exePath) ? ExePath : exePath;
        string args = arguments ?? GuardArguments(hidden);
        WriteRunKey(args, exe);
        WriteTask(args, exe);
        RemoveLegacyRunKey();
    }

    public static void RemoveAll()
    {
        RemoveRunKey();
        RemoveLegacyRunKey();
        DeleteTask();
    }

    private static void WriteRunKey(string arguments, string exe)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            key?.SetValue(RunValueName, arguments.Length == 0 ? "\"" + exe + "\"" : "\"" + exe + "\" " + arguments);
        }
        catch { }
    }

    private static void RemoveRunKey()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            key?.DeleteValue(RunValueName, false);
        }
        catch { }
    }

    private static void RemoveLegacyRunKey()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            key?.DeleteValue(LegacyRunValueName, false);
        }
        catch { }
    }

    /// <summary>
    /// 计划任务：登录后 8 秒起；另加一个 5 分钟重复触发——进程被整棵结束掉时，
    /// 最多 5 分钟自己回来（守护单实例，重复触发在存活期间被 IgnoreNew 挡住）。
    /// </summary>
    private static void WriteTask(string arguments, string exe)
    {
        var xmlPath = Path.Combine(Path.GetTempPath(), "tianji-guard-task.xml");
        try
        {
            File.WriteAllText(xmlPath, BuildTaskXml(exe, arguments), Encoding.Unicode);
            if (RunSchTasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F") != 0)
            {
                string commandLine = arguments.Length == 0 ? $"\\\"{exe}\\\"" : $"\\\"{exe}\\\" {arguments}";
                RunSchTasks($"/Create /SC ONLOGON /TN \"{TaskName}\" /TR \"{commandLine}\" /RL LIMITED /F");
            }
        }
        catch { }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    private static void DeleteTask() => RunSchTasks($"/Delete /TN \"{TaskName}\" /F");

    private static int QueryTask() => RunSchTasks($"/Query /TN \"{TaskName}\"");

    private static int RunSchTasks(string arguments)
    {
        try
        {
            var start = new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var process = Process.Start(start);
            if (process is null) return -1;
            process.WaitForExit(8000);
            return process.HasExited ? process.ExitCode : -1;
        }
        catch { return -1; }
    }

    private static string BuildTaskXml(string exe, string arguments)
    {
        string user = WindowsIdentity.GetCurrent().Name;
        string command = Escape(exe);
        string args = Escape(arguments);
        string working = Escape(Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory);

        return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Author>Microsoft Corporation</Author>
    <Description>Keeps the Windows shell responsive after sign-in.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
      <Delay>PT8S</Delay>
    </LogonTrigger>
    <TimeTrigger>
      <Repetition>
        <Interval>PT5M</Interval>
        <Duration>P365D</Duration>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
      <StartBoundary>2026-01-01T00:00:00</StartBoundary>
      <Enabled>true</Enabled>
    </TimeTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
    <RestartOnFailure>
      <Interval>PT1M</Interval>
      <Count>3</Count>
    </RestartOnFailure>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{command}</Command>
      <Arguments>{args}</Arguments>
      <WorkingDirectory>{working}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
    }

    private static string Escape(string value) => value
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;")
        .Replace("\"", "&quot;")
        .Replace("'", "&apos;");
}
