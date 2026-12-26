namespace Tianji.Core.Diag;

/// <summary>固定本机诊断目标，每文件共用一个有界后台writer；不进入导出包。</summary>
internal static class ClientTraceFiles
{
    private static readonly Lazy<BufferedTraceWriter> TickWriter = New("tianji_tick.log");
    private static readonly Lazy<BufferedTraceWriter> MarkWriter = New("tianji_marks.log");
    private static readonly Lazy<BufferedTraceWriter> PpWriter = New("tianji_pp.log");
    private static readonly Lazy<BufferedTraceWriter> FlashWriter = New("tianji_flash_trace.log");
    private static readonly Lazy<BufferedTraceWriter> FrameWriter = New("tianji_frames.log");
    private static readonly Lazy<BufferedTraceWriter> CombatWriter = new(() =>
        new(Path.Combine(Path.GetTempPath(), "tianji_combat.log"), maxFileBytes: 256 * 1024));
    static ClientTraceFiles()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var writer in new[] { TickWriter, MarkWriter, PpWriter, FlashWriter, FrameWriter, CombatWriter })
                if (writer.IsValueCreated) try { writer.Value.Stop(TimeSpan.FromMilliseconds(200)); } catch { }
        };
    }
    private static Lazy<BufferedTraceWriter> New(string name) => new(() => new(Path.Combine(Path.GetTempPath(), name)));
    public static void Tick(string text) => TickWriter.Value.Enqueue(text);
    public static void Frames(string text) => FrameWriter.Value.Enqueue(text);
    public static void Combat(string text) => CombatWriter.Value.Enqueue(text);
    public static void Marks(string text) => MarkWriter.Value.Enqueue(text);
    public static void Pp(string text) => PpWriter.Value.Enqueue(text);
    public static void Flash(string text)
    {
        try { FlashWriter.Value.Enqueue(text + Environment.NewLine); }
        catch { } // 诊断不可用时继续加载或刷新战斗。
    }
}
