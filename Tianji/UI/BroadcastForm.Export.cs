using Tianji.Core.Combat;

namespace Tianji.UI;

internal sealed partial class BroadcastForm
{
    private void AttachReportMenu()
    {
        var menu = new ContextMenuStrip();
        var export = menu.Items.Add("导出整局 Word…", null, (_, _) => ExportReport());
        var copy = menu.Items.Add("复制", null, (_, _) => _text.Copy());
        menu.Opening += (_, _) =>
        {
            export.Enabled = _text.TextLength > 0;
            copy.Enabled = _text.SelectionLength > 0;
        };
        _text.ContextMenuStrip = menu;
        Disposed += (_, _) => menu.Dispose();
    }

    private void ExportReport()
    {
        IWin32Window owner = TopLevel ? this : Owner ?? TopLevelControl ?? this;
        var report = BattleReportSnapshot.Capture(_broadcast, _cursor.Generation);
        if (report is null || report.Lines.Count == 0)
        {
            MessageBox.Show(owner, report is null ? "播报刚切换对局，请刷新后再导出。" : "当前没有可以导出的战斗播报。",
                "导出战斗播报", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "Word 文档 (*.docx)|*.docx", DefaultExt = "docx", AddExtension = true,
            FileName = $"战斗播报-{DateTime.Now:yyyyMMdd-HHmmss}.docx", RestoreDirectory = true
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;
        string staging = Path.Combine(Path.GetDirectoryName(dialog.FileName)!, $".tianji-battle-report-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var document = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                BattleReportWord.Write(document, report);
            File.Move(staging, dialog.FileName, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Xml.XmlException)
        {
            MessageBox.Show(owner, "无法保存 Word，请检查文件是否正在使用、保存位置是否可写。",
                "导出战斗播报", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
