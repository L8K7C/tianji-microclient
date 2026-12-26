using Tianji.Core;

namespace Tianji.UI;

/// <summary>数据面板：票据、FlashVars、帧统计（对应原版 StatusWidget / WatcherWidget 的信息面）。</summary>
public sealed class FeaturesPanel : ClientSurfaceForm
{
    private readonly TextBox _log = new() { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Font = UiFont.Pt("Consolas", 9f) };

    public FeaturesPanel(GameForm game)
    {
        Text = "运行状态";
        ClientSize = new Size(560, 420);
        Controls.Add(_log);
        var t = game.Tag as LoginTicket;
        _log.AppendText("天机辅助 运行状态\r\n");
        _log.AppendText("配置目录: " + AppConfig.OwnDir + "\r\n");
        _log.AppendText("速度因子: " + Program.Config.SpeedFactor + "\r\n");
        _log.AppendText("场景码  : " + Program.Config.BackgroundSceneCode + "\r\n");
        _log.AppendText("主 SWF  : " + RocoApi.MainSwf + "\r\n");
        _log.AppendText("ADF 帧头: [u16 len][u16 op][payload]\r\n");
    }
}
