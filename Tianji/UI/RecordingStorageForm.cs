using Tianji.Core.Replay;

namespace Tianji.UI;

internal sealed class RecordingStorageForm : ClientSurfaceForm
{
    private readonly TextBox _video = new() { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "录屏保存位置" };
    private readonly TextBox _replay = new() { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "游戏回放保存位置" };
    private readonly NumericUpDown _limit = new() { DecimalPlaces = 1, Increment = 0.1m, Minimum = RecordingStorage.MinGb,
        Maximum = RecordingStorage.MaxGb, Width = 110, AccessibleName = "录屏上限（GB）" };
    internal RecordingMigration.Result? Migration { get; private set; }

    internal RecordingStorageForm(RecordingStorage initial)
    {
        Text = "录屏和游戏回放的存储设置";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var grid = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Controls.Add(grid);
        AddFolder("录屏视频", _video, initial.VideoDirectory, 0, true);
        AddFolder("游戏回放", _replay, initial.ReplayDirectory, 1, false);
        grid.Controls.Add(LabelFor("录屏上限（GB）"), 0, 2);
        _limit.Value = initial.VideoLimitGb;
        grid.Controls.Add(_limit, 1, 2);
        var note = LabelFor("「保存」只改新对局的位置。「一键迁移」也搬旧文件，核对成功后清理原件。\n迁移放不下的录屏留在旧盘。平时录屏超限会先清理最旧的自动录屏。");
        grid.Controls.Add(note, 0, 3);
        grid.SetColumnSpan(note, 3);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "保存", AutoSize = true };
        var reset = new Button { Text = "恢复默认位置", AutoSize = true };
        var migrate = new Button { Text = "一键迁移", AutoSize = true };
        var status = LabelFor("");
        status.MaximumSize = new Size(480, 0);
        grid.Controls.Add(status, 0, 4);
        grid.SetColumnSpan(status, 3);
        CancellationTokenSource? running = null;
        RecordingStorage Chosen() => new(_video.Text, _replay.Text, _limit.Value);
        void UpdateSources()
        {
            var sources = RecordingMigration.Sources(initial, Chosen());
            var paths = new List<string>();
            if (!RecordingStorage.SameFolder(sources.Video, _video.Text)) paths.Add("原录屏：" + sources.Video);
            if (!RecordingStorage.SameFolder(sources.Replay, _replay.Text)) paths.Add("原回放：" + sources.Replay);
            migrate.Enabled = paths.Count != 0;
            status.Text = string.Join("\n", paths);
        }
        _video.TextChanged += (_, _) => UpdateSources();
        _replay.TextChanged += (_, _) => UpdateSources();
        UpdateSources();
        FormClosing += (_, e) =>
        {
            if (running is null) return;
            e.Cancel = true;
            running.Cancel();
            status.Text = "正在停止，已搬好的文件保留在新位置。";
        };
        migrate.Click += async (_, _) =>
        {
            var chosen = Chosen();
            using var stop = new CancellationTokenSource();
            running = stop;
            foreach (Control control in grid.Controls)
                if (control != buttons && control != status) control.Enabled = false;
            migrate.Enabled = save.Enabled = reset.Enabled = false;
            cancel.Text = "停止迁移";
            cancel.DialogResult = DialogResult.None;
            EventHandler stopClick = (_, _) => { stop.Cancel(); status.Text = "正在停止迁移…"; };
            cancel.Click += stopClick;
            status.Text = "正在检查旧文件…";
            var progress = new Progress<string>(message => { if (!IsDisposed && running == stop && !stop.IsCancellationRequested) status.Text = message; });
            try
            {
                Migration = await Task.Run(() => RecordingMigration.SaveAndMove(initial, chosen, progress, stop.Token));
                running = null;
                MessageBox.Show(this, Migration.Summary(), "旧文件迁移", MessageBoxButtons.OK, MessageBoxIcon.Information);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
            { MessageBox.Show(this, ex.Message, "迁移未完成", MessageBoxButtons.OK, MessageBoxIcon.Information); }
            finally
            {
                running = null;
                cancel.Click -= stopClick;
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Text = "取消";
                foreach (Control control in grid.Controls) control.Enabled = true;
                save.Enabled = reset.Enabled = true;
                UpdateSources();
            }
        };
        reset.Click += (_, _) => { _video.Text = RecordingStorage.Default.VideoDirectory; _replay.Text = RecordingStorage.Default.ReplayDirectory; };
        save.Click += (_, _) =>
        {
            try
            {
                RecordingStorage.Save(initial, new(_video.Text, _replay.Text, _limit.Value));
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
            { MessageBox.Show(this, ex.Message, "存储设置未保存", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        };
        buttons.Controls.AddRange([cancel, save, migrate, reset]);
        grid.Controls.Add(buttons, 0, 5);
        grid.SetColumnSpan(buttons, 3);
        AcceptButton = save;
        CancelButton = cancel;

        void AddFolder(string caption, TextBox field, string value, int row, bool video)
        {
            field.Text = value;
            grid.Controls.Add(LabelFor(caption), 0, row);
            grid.Controls.Add(field, 1, row);
            var choose = new Button { Text = "选择位置", AutoSize = true, AccessibleName = "选择" + caption + "位置" };
            choose.Click += (_, _) =>
            {
                using var picker = new FolderBrowserDialog { UseDescriptionForTitle = true,
                    Description = video ? "选择存放位置，天机会使用其中的「天机录屏」文件夹" : "选择存放位置，天机会使用其中的「天机回放」文件夹",
                    SelectedPath = field.Text };
                if (picker.ShowDialog(this) == DialogResult.OK) field.Text = RecordingStorage.PickFolder(picker.SelectedPath, video);
            };
            grid.Controls.Add(choose, 2, row);
        }
    }

    private static Label LabelFor(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left,
        Margin = new Padding(3, 6, 8, 6) };
}
