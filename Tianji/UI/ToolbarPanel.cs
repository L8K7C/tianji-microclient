using Tianji.Core;

namespace Tianji.UI;

/// <summary>工具栏：与原版 ToolbarWidget 的模块一一对应，先给可运行骨架。</summary>
public sealed class ToolbarPanel : Panel
{
    private readonly GameForm _game;
    private readonly FlowLayoutPanel _flow = new ClientGlassFlowPanel() { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };

    public ToolbarPanel(GameForm game)
    {
        _game = game;
        Dock = DockStyle.Bottom;
        Height = 40;
        BackColor = Color.FromArgb(24, 32, 28);
        Controls.Add(_flow);

        Add("战斗加速", () =>
        {
            var cfg = Program.Config;
            cfg.SpeedFactor = cfg.SpeedFactor >= 4m ? 1m : cfg.SpeedFactor + 0.10m;
            cfg.Save();
            _game.ChangePlaybackSpeed(cfg.SpeedFactor);
        });
        Add("图鉴缓存", () => _game.ExecScript("try{swf('angel_swf_box').Play();}catch(e){}"));
        Add("重载游戏", () => _game.LoadGame());
        Add("数据面板", () =>
        {
            var f = new FeaturesPanel(_game);
            UiScaling.ApplyForm(f, UiScaling.Current);
            f.Show(_game);
        });
        Add("设置", () =>
        {
            using var f = new ConfigDialog();
            UiScaling.ApplyForm(f, UiScaling.Current);
            f.ShowDialog(_game);
        });
    }

    private void Add(string text, Action onClick)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = false,
            Width = 92,
            Height = 30,
            Margin = new Padding(4, 5, 0, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(44, 58, 50),
            ForeColor = Color.FromArgb(226, 240, 232)
        };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => onClick();
        _flow.Controls.Add(b);
    }
}
