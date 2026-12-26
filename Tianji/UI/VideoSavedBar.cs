using System.Drawing;

namespace Tianji.UI;

/// <summary>
/// 打完一场弹出的小条：「本场录像 3:42 · 6.1 MB  [导出视频] [打开文件夹] [丢弃]」。
/// 不抢焦点、不模态，贴在主窗右下角；30 秒没人理自动收起（录像留在临时目录，回放助手「打开录像」里还能找到）。
/// </summary>
internal sealed class VideoSavedBar : ClientSurfaceForm
{
    private readonly Label _text = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _export = new() { Text = "导出视频", FlatStyle = FlatStyle.System };
    private readonly Button _open = new() { Text = "打开文件夹", FlatStyle = FlatStyle.System };
    private readonly Button _drop = new() { Text = "丢弃", FlatStyle = FlatStyle.System };
    private readonly System.Windows.Forms.Timer _autoHide = new() { Interval = 30_000 };

    public string FilePath { get; private set; } = "";
    public event Action<string>? ExportRequested;
    public event Action<string>? OpenRequested;
    public event Action<string>? DiscardRequested;

    protected override bool ShowWithoutActivation => true;

    public VideoSavedBar()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        BackColor = Color.FromArgb(0x26, 0x2B, 0x33);
        ForeColor = Color.White;
        ClientSize = new Size(470, 40);
        _text.SetBounds(10, 0, 210, 40);
        _export.SetBounds(224, 7, 76, 26);
        _open.SetBounds(304, 7, 88, 26);
        _drop.SetBounds(396, 7, 64, 26);
        Controls.AddRange(new Control[] { _text, _export, _open, _drop });
        _export.Click += (_, _) => { var f = FilePath; Hide(); ExportRequested?.Invoke(f); };
        _open.Click += (_, _) => OpenRequested?.Invoke(FilePath);
        _drop.Click += (_, _) => { var f = FilePath; Hide(); DiscardRequested?.Invoke(f); };
        _autoHide.Tick += (_, _) => { _autoHide.Stop(); Hide(); };
        UiScaling.ApplyForm(this, UiScaling.Current);
    }

    /// <summary>显示一条录像；<paramref name="anchor"/> = 主窗屏幕矩形（贴它右下角）。</summary>
    public void ShowFor(IWin32Window owner, Rectangle anchor, string file, TimeSpan duration, long bytes)
    {
        FilePath = file;
        _text.Text = $"本场录像 {(int)duration.TotalMinutes}:{duration.Seconds:00} · {bytes / 1048576.0:0.0} MB";
        Location = new Point(anchor.Right - Width - 16, anchor.Bottom - Height - 16);
        _autoHide.Stop();
        _autoHide.Start();
        if (!Visible) Show(owner);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _autoHide.Dispose();
        base.Dispose(disposing);
    }
}
