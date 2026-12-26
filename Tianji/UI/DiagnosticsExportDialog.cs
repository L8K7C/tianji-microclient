using Tianji.Core.Diag;

namespace Tianji.UI;

internal static class DiagnosticsExportDialog
{
    private const string Title = "天机 · 导出诊断";
    private static bool _open;
    internal static event Action? CapturePerformanceRequested;

    public static async Task ShowAsync(IWin32Window owner)
    {
        if (_open) return;
        _open = true;
        try
        {
            // Capture the last partial window on the UI thread before the modal picker changes focus.
            foreach (var callback in CapturePerformanceRequested?.GetInvocationList() ?? [])
                try { ((Action)callback)(); } catch { /* A failed observer must not prevent export. */ }
            using var picker = new SaveFileDialog
            {
                Title = "保存天机诊断包", Filter = "诊断压缩包 (*.zip)|*.zip", DefaultExt = "zip",
                AddExtension = true, FileName = $"天机诊断-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            };
            if (picker.ShowDialog(owner) != DialogResult.OK) return;
            string path = picker.FileName;
            ClientDiagnostics.Record("export-requested", ClientDiagnostics.Fields());
            int count = await Task.Run(() => ClientDiagnostics.Export(path));
            ClientMessageBox.Show(owner, count == 0 ? "暂时没有可导出的诊断记录。" :
                "诊断包已保存，包含本机仍保留的近期和历史诊断。你可以先查看，再把 ZIP 文件发给维护者。\n\n" + path,
                Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ClientMessageBox.Show(owner, "无法保存诊断包，请换一个可写入的目录再试。",
                Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _open = false; }
    }
}
