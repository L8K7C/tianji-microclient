using System.Drawing;
using System.Runtime.InteropServices;

namespace Tianji.UI;

/// <summary>查询助手的查询项（GameForm 负责真正去查，页面只管摆和显示）。</summary>
internal enum QueryKind
{
    Room,
    Nickname,
    RankNumber,
    LadderBoard,
    LastLineup,
    RankLadder,
    RankElement,
    RecordLadder,
    RecordElement,
}

/// <summary>查询助手页面。宿主负责游戏目录、天机服务和本地资料查询。</summary>
internal sealed class QueryPanel : TjPage
{
    private readonly Func<QueryKind, uint, CancellationToken, Task<string>> _run;
    private readonly Func<QueryKind, uint> _defaultTarget;
    private readonly Func<bool> _ensureAgreement;
    private readonly TextBox _qq = CreateQueryInput("战绩默认本人", PixelTextRenderer.NeedsCorrection);
    private readonly TextBox _rank = CreateQueryInput("排名反查用", PixelTextRenderer.NeedsCorrection);
    private readonly TextBox _result = new();
    private bool _recordLadder = true;
    private bool _rankLadder = true;
    private bool _running;
    private readonly Control[] _serviceControls;

    public QueryPanel(Action<string>? status, Func<QueryKind, uint, CancellationToken, Task<string>> run,
        Func<QueryKind, uint> defaultTarget, Action openAgreement,
        Func<bool> ensureAgreement, Action openMotorcade) : base(status)
    {
        _run = run;
        _defaultTarget = defaultTarget;
        _ensureAgreement = ensureAgreement;

        Panel(6, 80, "");
        Caption("共享上传：固定开启", 10, Row2, 90);
        Btn("使用协议", 10, Row3, 72, openAgreement);

        // ① 信息查询
        Panel(92, 214, "信息查询");
        Caption("我的:", 100, Row1, 36);
        if (Environment.GetEnvironmentVariable("TIANJI_MOTORCADE_UI") == "1")
            Btn("车队管理", 138, Row1, 78, openMotorcade, "查看本机窗口、队伍名单和对局考勤");
        else Btn("查询积分", 138, Row1, 78, null, "天机查询目前无需积分");
        Btn("天梯排行榜", 222, Row1, 78, () => Run(QueryKind.LadderBoard),
            "列出本机已缓存的官方天梯榜：前 20 名 + 我附近的名次段");
        Caption("通用:", 100, Row2, 36);
        Btn("查询房间", 138, Row2, 78, () => Run(QueryKind.Room), "查询官方房间目录和在线人数");
        Btn("查询昵称", 222, Row2, 78, () => Run(QueryKind.Nickname), "按右边填写的 QQ 查询昵称");
        Caption("天梯:", 100, Row3, 36);
        Btn("排名反查", 138, Row3, 78, () => Run(QueryKind.RankNumber), "按右边填写的名次查询天梯榜");
        Btn("最近阵容", 222, Row3, 78, () => Run(QueryKind.LastLineup), "按 QQ 查最近一次收录的出战阵容");

        // ② 段位查询
        Panel(312, 104, "段位查询");
        Radio("天梯当前", "rank", 320, Row1, 90, true, () => _rankLadder = true);
        Radio("系别最高", "rank", 320, Row2, 90, false, () => _rankLadder = false);
        Btn("立即查询", 320, Row3, 88, () => Run(_rankLadder ? QueryKind.RankLadder : QueryKind.RankElement),
            "按 QQ 查询天梯当前段位或系别最高段位");

        // ③ 战绩查询
        Panel(422, 104, "战绩查询");
        Radio("天梯总览", "record", 430, Row1, 90, true, () => _recordLadder = true);
        Radio("系别总览", "record", 430, Row2, 90, false, () => _recordLadder = false);
        Btn("立即查询", 430, Row3, 88, () => Run(_recordLadder ? QueryKind.RecordLadder : QueryKind.RecordElement),
            "按 QQ 查询天机收录的对局胜负、换宠和卡秒统计");

        Panel(532, 421, "查询结果");
        Caption("QQ:", 640, 2, 26);
        _qq.SetBounds(668, 3, 120, 20);
        _qq.Font = SmallFont;
        _qq.BorderStyle = BorderStyle.FixedSingle;
        _qq.MaxLength = 10;
        Controls.Add(_qq);
        Caption("名次", 800, 2, 38);
        _rank.SetBounds(840, 3, 105, 20);
        _rank.Font = SmallFont;
        _rank.BorderStyle = BorderStyle.FixedSingle;
        _rank.MaxLength = 5;
        Controls.Add(_rank);
        _result.SetBounds(540, 26, 405, 94);
        _result.Multiline = true;
        _result.ReadOnly = true;
        _result.ScrollBars = ScrollBars.Vertical;
        _result.BorderStyle = BorderStyle.None;
        _result.BackColor = TjTheme.Pane;
        _result.Font = SmallFont;
        _result.Text = "同意数据协议后可使用查询助手。\r\n开启「共享数据」才向天机提交游戏资料和本人对局摘要。";
        Controls.Add(_result);
        _serviceControls = Controls.Cast<Control>().ToArray();
    }

    public void SetSharing(bool enabled, bool accepted, bool accountChanged)
    {
        if (!accepted || accountChanged)
            _result.Text = accepted ? "请选择要查询的项目。" : "请打开「使用协议」，同意后使用查询助手。";
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, string text);

    private static TextBox CreateQueryInput(string hint, bool correctDpi)
    {
        var box = new TextBox { PlaceholderText = hint };
        if (correctDpi)
        {
            // 原生编辑框按输入文字的字体画空值提示，避免 WinForms 再按系统 DPI 放大灰字。
            const uint EmSetCueBanner = 0x1501;
            box.AccessibleDescription = hint;
            box.HandleCreated += (_, _) =>
                box.PlaceholderText = SendMessageW(box.Handle, EmSetCueBanner, 0, hint) != 0 ? string.Empty : hint;
        }
        return box;
    }

    private uint Target(QueryKind kind)
    {
        if (kind is QueryKind.Room or QueryKind.LadderBoard) return 0;
        var input = (kind == QueryKind.RankNumber ? _rank : _qq).Text.Trim();
        if (input.Length == 0 && kind != QueryKind.RankNumber) return _defaultTarget(kind);
        if (uint.TryParse(input, out var target) && target != 0) return target;
        throw new InvalidOperationException(kind == QueryKind.RankNumber ? "请输入有效名次。" : "请输入有效 QQ 号。");
    }

    private async void Run(QueryKind kind)
    {
        if (_running) { Status?.Invoke("查询助手：上一项仍在查询，请稍候"); return; }
        _running = true;
        string text;
        try
        {
            if (!_ensureAgreement()) return;
            uint target = Target(kind);
            if (kind != QueryKind.Room) _result.Text = "正在查询…";
            Status?.Invoke("查询助手：正在查询…");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            text = await _run(kind, target, timeout.Token);
        }
        catch (OperationCanceledException) { text = "查询超时，请稍后重试。"; }
        catch (Exception ex) { text = "查询出错：" + ex.Message; }
        finally { _running = false; }
        if (IsDisposed) return;
        if (kind == QueryKind.Room)
            ClientMessageBox.Show(this, text, "查询房间", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else
            _result.Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
        Status?.Invoke("查询助手：" + text.Split('\n')[0].TrimEnd('\r'));
    }

}
