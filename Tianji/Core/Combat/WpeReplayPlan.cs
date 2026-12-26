namespace Tianji.Core.Combat;

/// <summary>
/// 回放脚本时把帧整理成服务端认的形状：
///   1. 每个动作(0x0B0003)后面必须跟一个 0x0B0006（动画结束）；没有就补，脚本自带的照抄；
///   3. oneBattle 时发到第一次逃跑(type=4)就收手：脚本里 8 次循环是给"多场"用的，
///
/// </summary>
public static class WpeReplayPlan
{
    public const uint CmdFight = 0x0B0003;
    public const uint CmdMvEnd = 0x0B0006;

    /// <summary>动作类型：1=技能 2=换宠 3=使用道具 4=逃跑（game_swf UseSkillType）。</summary>
    public static int ActionType(WpeStep step) =>
        step.Kind == WpeStepKind.Frame && step.Cmd == CmdFight && step.Body is { Length: > 0 } b ? b[0] : -1;

    public static List<WpeStep> Normalize(List<WpeStep> src, bool skipItemActions, bool oneBattle)
    {
        var list = new List<WpeStep>(src.Count + 16);
        for (int i = 0; i < src.Count; i++)
        {
            var f = src[i];
            if (f.Kind != WpeStepKind.Frame) continue;
            bool isAction = f.Cmd == CmdFight;
            if (isAction && skipItemActions && ActionType(f) == 3) continue;   // 嗑药
            if (f.Cmd == CmdMvEnd)
            {
                // mvend 只有紧跟动作才有意义；脚本里给被跳过的嗑药帧配的那个丢掉。
                if (list.Count == 0 || list[^1].Cmd != CmdFight) continue;
                list.Add(f);
                continue;
            }
            list.Add(f);
            if (!isAction) continue;
            bool nextIsMvEnd = i + 1 < src.Count
                               && src[i + 1].Kind == WpeStepKind.Frame
                               && src[i + 1].Cmd == CmdMvEnd;
            if (nextIsMvEnd) list.Add(src[++i]);
            else list.Add(new WpeStep(WpeStepKind.Frame, CmdMvEnd, new byte[4], 1));
            if (oneBattle && ActionType(f) == 4) break;   // 第一次逃跑 = 这一场打完
        }
        return list;
    }
}
