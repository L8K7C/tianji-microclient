using System.Globalization;
using Tianji.Core.Diag;
using Tianji.Core.Server;

namespace Tianji.UI;

internal sealed class StallReportForm : ClientSurfaceForm
{
    public StallReportForm(DelayReport[] delayReports, Func<DelayReport, Task<DelayReportResult>> reportDelay)
    {
        Text = "举报反馈";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(540, 370);
        MinimumSize = new Size(420, 300);
        AutoScaleMode = AutoScaleMode.Font;
        Font = TjTheme.Ui;
        ShowInTaskbar = false;

        var layout = new ClientGlassTablePanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var instructions = new Label
        {
            AutoSize = true, MaximumSize = new Size(480, 0),
            Text = "单局检测到超过 10 次卡秒，结算后可举报。两位不同举报者提交后，对手会进入共享屏蔽名单。",
        };
        var records = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "选择举报记录" };
        var preview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, AccessibleName = "举报内容" };
        var status = new Label { AutoSize = true, ForeColor = SystemColors.GrayText };
        var buttons = new ClientGlassFlowPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = false };
        var copy = new Button { Text = "复制举报内容", AutoSize = true, Enabled = false };
        var submit = new Button { Text = "举报卡秒", AutoSize = true, Enabled = false };
        var submitted = new HashSet<uint>();
        var folder = new Button { Text = "证据文件夹", AutoSize = true };
        var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
        folder.Click += (_, _) => StallReport.OpenDirectory();
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(preview.Text); status.Text = "已复制，请到举报或反馈入口粘贴。"; }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = "剪贴板暂不可用，可以选中正文手动复制。"; }
        };

        var paths = StallReport.Recent();
        bool hasRecords = delayReports.Length + paths.Length > 0;
        var export = new Button { Text = "导出诊断…", AutoSize = true, Visible = !hasRecords };
        export.Click += async (_, _) => await DiagnosticsExportDialog.ShowAsync(this);
        copy.Visible = hasRecords;
        records.Items.AddRange(delayReports.Select(r => $"卡秒 · {r.At:HH:mm:ss} · {r.Opponent} · {r.Count} 次").ToArray());
        records.Items.AddRange(paths.Select(ReportTitle).ToArray());
        records.SelectedIndexChanged += (_, _) =>
        {
            copy.Enabled = false;
            submit.Enabled = false;
            status.Text = "";
            int index = records.SelectedIndex;
            if (index < 0) return;
            if (index < delayReports.Length)
            {
                var report = delayReports[index];
                preview.Text = $"时间：{report.At:yyyy-MM-dd HH:mm:ss}\r\n对手 QQ：{report.Opponent}\r\n" +
                    $"对手昵称：{report.Name}\r\n本局检测到的卡秒次数：{report.Count}";
                copy.Enabled = true;
                submit.Enabled = !submitted.Contains(report.Opponent);
                return;
            }
            try
            {
                preview.Text = File.ReadAllText(paths[index - delayReports.Length]).Trim();
                copy.Enabled = preview.TextLength > 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                preview.Text = "这份证据无法读取，请选择其他记录或查看证据文件夹。";
            }
        };
        submit.Click += async (_, _) =>
        {
            if (records.SelectedIndex is < 0 || records.SelectedIndex >= delayReports.Length) return;
            var report = delayReports[records.SelectedIndex];
            var confirmation = $"将对手 QQ {report.Opponent} 和本局检测到的 {report.Count} 次卡秒提交给天机，确认举报？";
            if (ClientMessageBox.Show(this, confirmation, "举报卡秒", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            submit.Enabled = false;
            records.Enabled = false;
            status.Text = "正在提交举报…";
            var result = await reportDelay(report);
            if (IsDisposed) return;
            records.Enabled = true;
            if (result != DelayReportResult.Failed) submitted.Add(report.Opponent);
            submit.Enabled = result == DelayReportResult.Failed;
            status.Text = result switch
            {
                DelayReportResult.Submitted => "举报已提交。",
                DelayReportResult.AlreadyReported => "你已举报过该玩家，本次没有重复计票。",
                _ => "举报提交失败，请稍后再试。",
            };
        };
        if (hasRecords) records.SelectedIndex = 0;
        else
        {
            records.Enabled = false;
            preview.Text = "暂无符合条件的卡秒对局或卡加载记录。可以导出诊断，附上发生时间和截图后反馈。";
        }

        buttons.Controls.AddRange(new Control[] { submit, copy, export, folder, close });
        layout.Controls.Add(instructions, 0, 0);
        layout.Controls.Add(records, 0, 1);
        layout.Controls.Add(preview, 0, 2);
        layout.Controls.Add(status, 0, 3);
        layout.Controls.Add(buttons, 0, 4);
        Controls.Add(layout);
        CancelButton = close;
    }

    private static string ReportTitle(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var parts = name.Split('_');
        return parts.Length == 3 && DateTime.TryParseExact(parts[2], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var time) ? $"{time:yyyy-MM-dd HH:mm:ss}   对手 {parts[1]}" : name;
    }
}
