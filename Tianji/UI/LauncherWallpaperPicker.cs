using System.Drawing;
using System.Windows.Forms;

namespace Tianji.UI;

internal sealed class LauncherWallpaperPicker : ClientSurfaceForm
{
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly Panel _preview = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(25, 28, 36) };
    private readonly Label _hint = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _apply = new() { Text = "应用", DialogResult = DialogResult.OK, AutoSize = true, Enabled = false };
    private readonly System.Windows.Forms.Timer _timer = new();
    private LauncherWallpaper? _image;

    public LauncherWallpaperEntry? Selection => _list.SelectedItem as LauncherWallpaperEntry;

    public LauncherWallpaperPicker()
    {
        Text = "选择 Wallpaper Engine 壁纸";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(640, 355);

        var open = new Button { Text = "手动选择项目…", AutoSize = true };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new ClientGlassFlowPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, _apply, open]);
        var layout = new ClientGlassTablePanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 2, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_list, 0, 0);
        layout.Controls.Add(_preview, 1, 0);
        layout.Controls.Add(_hint, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        layout.SetColumnSpan(_hint, 2);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = _apply;
        CancelButton = cancel;

        _hint.Text = "正在查找本机壁纸…";
        _list.SelectedIndexChanged += (_, _) => UpdatePreview();
        _preview.Paint += (_, e) =>
        {
            try { _image?.Draw(e.Graphics, _preview.Width, _preview.Height); }
            catch (Exception ex) when (LauncherForm.IsBackgroundError(ex)) { ClearPreview(); }
        };
        _timer.Tick += (_, _) =>
        {
            if (_image is null) return;
            try { _image.Advance(); _timer.Interval = _image.Delay; _preview.Invalidate(); }
            catch (Exception ex) when (LauncherForm.IsBackgroundError(ex)) { ClearPreview(); }
        };
        open.Click += (_, _) => Browse();
        Shown += async (_, _) =>
        {
            var entries = await Task.Run(LauncherWallpaperLibrary.ReadInstalled);
            if (IsDisposed) return;
            _list.Items.AddRange(entries.Cast<object>().ToArray());
            if (_list.Items.Count == 0) _hint.Text = "未找到本机壁纸。可以手动打开壁纸目录下的 project.json。";
            else if (Selection is null) _list.SelectedIndex = 0;
        };
    }

    private void Browse()
    {
        using var picker = new OpenFileDialog
        {
            Title = "选择 Wallpaper Engine 项目或视频",
            Filter = "Wallpaper Engine 项目 (project.json)|project.json|本地视频 (*.mp4)|*.mp4",
            CheckFileExists = true,
            RestoreDirectory = true
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        var entry = string.Equals(Path.GetExtension(picker.FileName), ".mp4", StringComparison.OrdinalIgnoreCase)
            ? new LauncherWallpaperEntry(Path.GetFileNameWithoutExtension(picker.FileName), "视频", null, picker.FileName)
            : LauncherWallpaperLibrary.ReadProject(picker.FileName);
        if (entry is null)
        {
            _hint.Text = "这个项目没有可用的预览图或 MP4 视频。";
            return;
        }
        int index = _list.Items.IndexOf(entry);
        _list.SelectedIndex = index >= 0 ? index : _list.Items.Add(entry);
    }

    private void UpdatePreview()
    {
        ClearPreview();
        var entry = Selection;
        if (entry?.Preview is { } path)
        {
            try { _image = LauncherWallpaper.Load(path); }
            catch (Exception ex) when (LauncherForm.IsBackgroundError(ex)) { }
        }
        if (_image is { IsAnimated: true })
        {
            _timer.Interval = _image.Delay;
            _timer.Start();
        }
        _preview.Invalidate();
        _apply.Enabled = _image is not null || entry?.Video is not null;
        _hint.Text = entry?.Video is not null ? "应用后，启动器将静音循环播放原视频。"
            : _image is not null ? "启动器使用此项目自带的预览图。"
            : "这张壁纸没有可用的预览。";
    }

    private void ClearPreview()
    {
        _timer.Stop();
        _image?.Dispose();
        _image = null;
        _preview.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
