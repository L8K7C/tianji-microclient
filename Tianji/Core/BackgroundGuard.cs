using System.Diagnostics;
using System.IO.Pipes;
using System.Windows.Forms;
using Tianji.Core.Startup;

namespace Tianji.Core;

/// <summary>旧后台守护的命令行兼容入口。当前客户端不运行守护循环。</summary>
internal static class BackgroundGuard
{
    public const string Command = "--background-guard";
    private const string HiddenFlag = "--hidden";
    public const string PipeName = "tianji-guard";

    public static int Run(string[] args)
    {
        // 旧自启动或快捷方式仍可能传入该参数，直接退出，避免打开主窗口。
        _ = args;
        return 0;
    }

    private static Process? SpawnSelf(params string[] arguments)
    {
        if (Environment.ProcessPath is not { Length: > 0 } exe) return null;
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start);
    }

    /// <summary>仅供兼容旧安装命令。</summary>
    public static void StartNow(bool hidden = true)
    {
        try
        {
            SpawnSelf(hidden ? new[] { Command, HiddenFlag } : new[] { Command });
        }
        catch { }
    }

    /// <summary>
    /// 命令行控制入口：--guard-status / --guard-stop / --guard-open / --guard-tray /
    /// --guard-install / --guard-uninstall。走命名管道，要求守护已经在跑（install 除外）。
    /// </summary>
    public static int Control(string command)
    {
        command = command.Trim().ToLowerInvariant();
        if (command == "install") return InstallFromCommandLine();
        if (command == "uninstall") return UninstallFromCommandLine();

        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(1200);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            using var reader = new StreamReader(pipe);
            writer.WriteLine(command);
            var reply = reader.ReadLine() ?? "";
            if (command == "status") Notify("后台守护：" + reply);
            return reply.StartsWith("ok", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        }
        catch
        {
            if (command == "status") Notify("后台守护没有在运行。");
            return 2;
        }
    }

    private static int InstallFromCommandLine()
    {

        StartupRegistration.Apply(true, hidden: true);
        StartNow();
        Notify("后台守护已注册：Run 键 + 计划任务，登录后自动以隐藏模式运行。");
        return 0;
    }

    private static int UninstallFromCommandLine()
    {
        Control("stop");
        StartupRegistration.RemoveAll();
        Notify("后台守护已停止，两条自启路径都已删除。");
        return 0;
    }

    private static void Notify(string text)
    {
        try
        {
            MessageBox.Show(text, "天机 · 后台守护", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch { }
    }
}
