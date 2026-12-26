using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Diag;

namespace Tianji.UI;

/// <summary>
/// 屏蔽报错：把 UI 线程 / 域 / Task 三处未处理异常收进日志，按去重规则决定要不要打扰用户。
/// 开关 = 基础设置 → 微端设置 → 屏蔽报错。
/// </summary>
internal static class CrashShield
{
    private static readonly ErrorDigest Digest = new();
    private static bool _installed;
    private static bool _domainHookInstalled;
    private static bool _suppress = true;
    private static Action<string>? _status;

    public static bool Suppress { get => _suppress; set => _suppress = value; }
    public static int Count => Digest.Total;
    public static string? LastLogFile { get; private set; }

    /// <summary>在读配置前记录启动期异常，完整错误处理仍等 WinForms 初始化。</summary>
    public static void InstallDomainHook()
    {
        if (_domainHookInstalled) return;
        _domainHookInstalled = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var exception = e.ExceptionObject as Exception;
            ClientDiagnostics.RecordException(exception, "domain", e.IsTerminating);
            if (_installed) Handle(exception, "domain");
        };
    }

    public static void Install(bool suppress, Action<string>? status = null)
    {
        _suppress = suppress;
        _status = status;
        if (_installed) return;
        _installed = true;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        InstallDomainHook();
        Application.ThreadException += (_, e) =>
        {
            ClientDiagnostics.RecordException(e.Exception, "ui", fatal: false);
            Handle(e.Exception, "ui");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ClientDiagnostics.RecordException(e.Exception, "task", fatal: false);
            Handle(e.Exception, "task");
            e.SetObserved();
        };
    }

    public static void Handle(Exception? ex, string where)
    {
        var dir = Path.Combine(AppConfig.OwnDir, "logs");
        try
        {
            Directory.CreateDirectory(dir);
            var file = ErrorPolicy.PathFor(dir, DateTime.Now);
            File.AppendAllText(file, ErrorPolicy.Format(ex, where, DateTime.Now) + Environment.NewLine);
            LastLogFile = file;
        }
        catch { /* 日志写不进去也不能再抛 */ }

        var n = Digest.Record(ErrorPolicy.Tag(ex), Environment.TickCount64);
        if (_suppress)
        {
            if (Digest.ShouldSurface(n)) _status?.Invoke(ErrorPolicy.StatusFor(ex));
            return;
        }
        try
        {
            ClientMessageBox.Show(ErrorPolicy.OneLine(ex) + "\n\n日志：" + (LastLogFile ?? "-"),
                "天机 · 错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch { }
    }
}
