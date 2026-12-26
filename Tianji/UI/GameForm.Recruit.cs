using System.Drawing;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 娱乐助手 · 洛克征召。协议 / 规则见 Core/Combat/RecruitBp.cs。
/// 单机：本地自己走两边，不发包。联机：用游戏私聊发天机暗号，只和天机用户互通；战斗中不发。
/// 自动带宠还没接（BP 选的是物种，带宠要仓库里那只的 catchTime，仓库列表还没有来源）。
/// </summary>
public sealed partial class GameForm
{
    private RecruitForm? _recruit;
    private uint _recruitPeer;          // 联机对方 QQ（0 = 单机或没在 BP）
    private uint _recruitInviting;      // 已邀请、等对方回话的 QQ
    private long _recruitInviteAt;
    private int _recruitAckWait;        // 我们发出、还没收到回执的暗号数
    private bool _recruitMagic;         // 发起方选的赛制：true = 魔力赛制（每队 ≤ 16），随 Invite(1) 发给对方
    // 邀请有效期：接收方 55 秒内点「是」才发 Accept；发起方等 75 秒（留 20 秒给网络和弹窗）。
    // 11-02 实测：接收方 66 秒后才点「是」，发起方 60 秒就把邀请作废了，Accept 被忽略（tianji_battle 11:08:59.283）。
    private const int InviteAnswerMs = 55_000, InviteWaitMs = 75_000;

    /// <summary>构造时挂一次：收私聊里的天机暗号和我们代发私聊的回执。</summary>
    private void HookRecruit()
    {
        if (_battle is null) return;
        _battle.FrameIn += f =>
        {
            if (f.Head.CmdId == RecruitWire.CmdChatDown
                && RecruitWire.TryParseChat(f.Body, out var from, out var nick, out var text)
                && RecruitText.TryParse(text, out var msg, out var id))
            {
                try { BeginInvoke(new Action(() => OnRecruitMsg(from, nick, msg, id))); } catch { }
            }
            else if (f.Head.CmdId == RecruitWire.CmdChatUp && Volatile.Read(ref _recruitAckWait) > 0
                     && RecruitWire.TryParseAck(f.Body, out var ok, out var reason))
            {
                Interlocked.Decrement(ref _recruitAckWait);
                LogB($"recruit ack ok={ok} reason={reason}");
                if (!ok) try { BeginInvoke(new Action(() => OnRecruitSendFailed(reason))); } catch { }
            }
        };
    }

    private void StartRecruit(bool online)
    {
        if (_recruit is { IsDisposed: false }) { _recruit.Activate(); return; }
        var pool = RecruitPool();
        if (pool.Count == 0) { SetStatus("洛克征召：宠物图鉴还没加载（进游戏后再试）"); return; }
        if (!online)
        {
            var solo = AskRecruitSetup(false, "");
            if (solo is null) return;
            OpenRecruit(pool, solo: true, meIsA: true, peer: 0, "洛克征召 · 单机（红蓝两边都由你来走）", solo.Value.Magic);
            return;
        }
        if (_battle is not { SceneReady: true } b) { SetStatus("洛克征召：还没进游戏场景"); return; }
        if (b.InBattle) { SetStatus("洛克征召：对战中不能发邀请"); return; }
        var def = b.LastRivalId != 0 ? b.LastRivalId.ToString() : "";
        var setup = AskRecruitSetup(true, def);
        if (setup is null) return;
        if (!uint.TryParse(setup.Value.Qq.Trim(), out var qq) || qq == 0 || qq == b.MyUin) { SetStatus("洛克征召：QQ 号不对"); return; }
        _recruitMagic = setup.Value.Magic;
        if (!SendRecruit(qq, RecruitMsg.Invite, _recruitMagic ? 1 : 0)) { SetStatus("洛克征召：邀请没发出去"); return; }
        _recruitInviting = qq;
        _recruitInviteAt = Environment.TickCount64;
        SetStatus($"洛克征召：已邀请 {qq}，等对方接受（{InviteAnswerMs / 1000} 秒内）…");
        _ = ExpireInviteAsync(qq, _recruitInviteAt);
    }

    private async Task ExpireInviteAsync(uint qq, long at)
    {
        await Task.Delay(InviteWaitMs);
        if (_recruitInviting != qq || _recruitInviteAt != at) return;
        _recruitInviting = 0;
        LogB($"recruit invite expired to={qq}");
        SetStatus($"洛克征召：{qq} 一直没回应，邀请已取消");
    }

    private bool SendRecruit(uint qq, RecruitMsg m, int id = 0)
    {
        if (_battle is null) return false;
        Interlocked.Increment(ref _recruitAckWait);
        bool ok = _battle.SendRecruitChat(qq, RecruitText.Make(m, id));
        if (!ok) Interlocked.Decrement(ref _recruitAckWait);
        return ok;
    }

    private void OnRecruitSendFailed(string reason)
    {
        var why = string.IsNullOrWhiteSpace(reason) ? "服务器没收下这条消息" : reason;
        if (_recruitInviting != 0) { _recruitInviting = 0; SetStatus("洛克征召：邀请失败 —— " + why); return; }
        if (_recruit is { IsDisposed: false } && _recruitPeer != 0)
        {
            _recruit.CloseBy("暗号发送失败：" + why);
            _recruitPeer = 0;
        }
        SetStatus("洛克征召：" + why);
    }

    private void OnRecruitMsg(uint from, string nick, RecruitMsg msg, int id)
    {
        string who = nick.Length > 0 ? $"{nick}（{from}）" : from.ToString();
        LogB($"recruit recv from={from} msg={msg} id={id}");
        switch (msg)
        {
            case RecruitMsg.Invite:
            {
                if (_recruit is { IsDisposed: false } || _recruitInviting != 0 || _battle?.InBattle == true)
                {
                    SendRecruit(from, RecruitMsg.Decline);
                    SetStatus($"洛克征召：{who} 邀请你，但你正忙，已自动拒绝");
                    return;
                }
                long askedAt = Environment.TickCount64;
                bool magic = id == 1;
                var rule = magic ? $"魔力赛制（每队魔力 ≤ {RecruitBoard.MagicCap}）" : "标准赛制";
                var yes = GameDialog.Show(this, GameArea,
                    $"{who} 邀请你进行洛克征召：{rule}\n禁 6 选 6；对方红方禁用先手，你蓝方选择先手。接受吗？\n（{InviteAnswerMs / 1000} 秒内有效）",
                    "天机 · 洛克征召", MessageBoxButtons.YesNo) == DialogResult.Yes;
                if (!yes) { SendRecruit(from, RecruitMsg.Decline); return; }
                if (Environment.TickCount64 - askedAt > InviteAnswerMs)
                {
                    LogB($"recruit accept too late from={from} waited={Environment.TickCount64 - askedAt}");
                    SendRecruit(from, RecruitMsg.Decline);   // 对方大概已经作废了：明确告诉他，别让他白等
                    SetStatus($"洛克征召：{who} 的邀请已过期（超过 {InviteAnswerMs / 1000} 秒），请让对方重新邀请");
                    return;
                }
                if (!SendRecruit(from, RecruitMsg.Accept)) { SetStatus("洛克征召：接受没发出去"); return; }
                OpenRecruit(RecruitPool(), solo: false, meIsA: false, peer: from, $"洛克征召 · 对手 {who}（你是蓝方）", magic);
                return;
            }
            case RecruitMsg.Accept:
                if (_recruitInviting != from)
                {
                    LogB($"recruit accept ignored from={from} inviting={_recruitInviting}");   // 已作废 / 邀请的不是他
                    if (_recruit is not { IsDisposed: false }) SendRecruit(from, RecruitMsg.Cancel);   // 告诉对方别等了
                    return;
                }
                _recruitInviting = 0;
                OpenRecruit(RecruitPool(), solo: false, meIsA: true, peer: from, $"洛克征召 · 对手 {who}（你是红方）", _recruitMagic);
                return;
            case RecruitMsg.Decline:
                if (_recruitInviting != from) return;
                _recruitInviting = 0;
                SetStatus($"洛克征召：{who} 拒绝了邀请");
                return;
            case RecruitMsg.Ban:
            case RecruitMsg.Pick:
            {
                if (_recruit is not { IsDisposed: false } f || from != _recruitPeer) return;
                var err = f.ApplyRemote(msg, id);
                if (err is null) return;
                LogB($"recruit bad step from={from} {msg}({id}): {err}");
                SendRecruit(from, RecruitMsg.Cancel);
                f.CloseBy("对方这一步不合规（" + err + "），BP 已取消");
                _recruitPeer = 0;
                return;
            }
            case RecruitMsg.Cancel:
                if (from == _recruitInviting) { _recruitInviting = 0; SetStatus($"洛克征召：{who} 取消了"); return; }
                if (_recruit is not { IsDisposed: false } f2 || from != _recruitPeer) return;
                f2.CloseBy("对方取消了 BP");
                _recruitPeer = 0;
                SetStatus($"洛克征召：{who} 取消了 BP");
                return;
        }
    }

    private void OpenRecruit(IReadOnlyList<(int Id, string Name)> pool, bool solo, bool meIsA, uint peer, string title,
        bool magic = false)
    {
        if (pool.Count == 0) { SetStatus("洛克征召：宠物图鉴还没加载"); if (peer != 0) SendRecruit(peer, RecruitMsg.Cancel); return; }
        _recruitPeer = peer;
        var f = new RecruitForm(pool, solo, meIsA, title,
            (id, ready) => IconStore.TryGet(id, _battle?.Catalog?.Spirit((uint)id)?.IconSrc, ready),
            magic);   // 天机自己的头像缓存，缺的自动下载
        if (!solo) f.Move = (k, id) => SendRecruit(peer, k, id);
        f.Cancelled += reason =>
        {
            if (!solo && _recruitPeer == peer && peer != 0) SendRecruit(peer, RecruitMsg.Cancel);
            if (_recruitPeer == peer) _recruitPeer = 0;
            SetStatus("洛克征召：" + reason);
        };
        f.Finished += picks =>
        {
            if (_recruitPeer == peer) _recruitPeer = 0;
            var names = string.Join("、", picks.Select(id => PetName(id)));
            SetStatus("洛克征召：BP 完成 —— 你的阵容：" + names);
            // 2026-11-02 用户：选完自动带宠（和阵容管理「确认带宠」同一套：一键入库 → 要仓库列表 → 每种挑等级最高的带出）
            try { BeginInvoke(new Action(() => OfferRecruitCarry(picks.ToList(), names))); } catch { }
        };
        f.FormClosed += (_, _) => { if (ReferenceEquals(_recruit, f)) _recruit = null; };
        _recruit = f;
        LogB($"recruit open solo={solo} meIsA={meIsA} peer={peer} pool={pool.Count} magic={magic}");
        f.Show(this);
    }

    /// <summary>BP 完成后问一次要不要自动带宠；对战中 / 阵容操作没结束时 RunTeamAsync 自己会拦。</summary>
    private void OfferRecruitCarry(IReadOnlyList<int> picks, string names)
    {
        if (picks.Count == 0 || IsDisposed) return;
        var yes = GameDialog.Show(this, GameArea,
            $"BP 完成，你的阵容：\n{names}\n\n是否自动带上这 {picks.Count} 只？\n（先把背包宠物全部入库，再从仓库每种挑等级最高的那只带出）",
            "天机 · 洛克征召", MessageBoxButtons.YesNo) == DialogResult.Yes;
        if (!yes) { SetStatus("洛克征召：没有自动带宠，可在宠物助手手动带"); return; }
        _ = RunTeamAsync("BP 带宠", async (r, ct) =>
        {
            var (n, err) = await r.CarrySpeciesAsync(picks, ct);
            return err is null ? $"洛克征召：已带上 {n} 只" : $"洛克征召：带上 {n} 只；{err}";
        });
    }

    /// <summary>候选池：图鉴里编号 2000~4000 的宠物（同名只留编号最小那只），按编号排。</summary>
    private IReadOnlyList<(int Id, string Name)> RecruitPool()
    {
        var cat = _battle?.Catalog;
        if (cat is null) return Array.Empty<(int, string)>();
        var all = cat.AllSpirits
            .Where(s => RecruitBoard.InPool((int)s.Id) && !string.IsNullOrWhiteSpace(s.Name))
            .OrderBy(s => s.Id).ToList();
        var common = RecruitBoard.Common.ToHashSet();
        // 同名只留编号最小那只，但「常用」里的编号一律保留（天梯常见的可能正好是同名的另一形态）
        var keep = all.GroupBy(s => s.Name).Select(g => g.First().Id).ToHashSet();
        return all.Where(s => keep.Contains(s.Id) || common.Contains((int)s.Id))
            .Select(s => ((int)s.Id, s.Name))
            .ToList();
    }

    /// <summary>开局设置：赛制（标准 / 魔力 ≤ 16）+ 联机时对方 QQ。取消返回 null。</summary>
    private (string Qq, bool Magic)? AskRecruitSetup(bool online, string qq)
    {
        using var dlg = new ClientSurfaceForm
        {
            Text = online ? "洛克征召 · 联机" : "洛克征召 · 单机",
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(340, online ? 170 : 116),
            Font = new Font("Microsoft YaHei UI", 9f),
        };
        int y = 12;
        TextBox? box = null;
        if (online)
        {
            dlg.Controls.Add(new Label { Text = "对方的 QQ 号（对方也要用天机）：", AutoSize = true, Location = new Point(12, y) });
            box = new TextBox { Text = qq, Location = new Point(12, y + 24), Width = 316 };
            dlg.Controls.Add(box);
            y += 62;
        }
        var std = new RadioButton { Text = "标准赛制", AutoSize = true, Location = new Point(12, y), Checked = !Program.Config.RecruitMagic };
        var mag = new RadioButton { Text = $"魔力赛制（每队魔力 ≤ {RecruitBoard.MagicCap}）", AutoSize = true, Location = new Point(110, y),
            Checked = Program.Config.RecruitMagic };
        dlg.Controls.AddRange(new Control[] { std, mag });
        var ok = new Button { Text = online ? "邀请" : "开始", DialogResult = DialogResult.OK, Location = new Point(166, y + 40), Width = 76 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(252, y + 40), Width = 76 };
        dlg.Controls.AddRange(new Control[] { ok, cancel });
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        UiScaling.ApplyForm(dlg, UiScaling.Current);
        TjTheme.DarkForm(dlg);
        if (dlg.ShowDialog(this) != DialogResult.OK) return null;
        if (Program.Config.RecruitMagic != mag.Checked) { Program.Config.RecruitMagic = mag.Checked; Program.Config.Save(); }   // 记住上次的赛制
        return (box?.Text ?? "", mag.Checked);
    }
}

