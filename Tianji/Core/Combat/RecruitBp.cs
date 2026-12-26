using System.Text;

namespace Tianji.Core.Combat;

/// <summary>
/// 洛克征召（BanPick）。
///
/// 传输：游戏自带的私聊
///   上行 0x032459  帧头 ver=0 serial=0 uin=自己 ck=0；包体 08 &lt;对方QQ varint&gt; 12 &lt;len&gt; &lt;正文&gt;
///   下行 0x03245A  包体 08 &lt;发信人QQ&gt; 12 &lt;len&gt; &lt;发信人昵称 GBK&gt; 18 00 22 &lt;len&gt; &lt;正文&gt;
///   上行的回执也是 0x032459：0A 04 08 00 12 00 10 00 = 送达；内层字段1 非 0（如 -1）= 失败，内层字段2 是 GBK 原因（"对方不在线，请稍后再试吧！"）。
/// 暗号：用户决定用天机自己的，只和天机用户互通。正文全 ASCII。
/// 规则（用户决定）：每方禁 6 选 6；先禁后选，两段都按蛇形 A-B-B-A-A-B-B-A-A-B-B-A；A = 发起邀请的一方；
/// 候选 = 图鉴里编号 2000~4000 的宠物；禁 / 选过的谁都不能再用；每步 60 秒，到点自动取消。
/// </summary>
public static class RecruitWire
{
    public const uint CmdChatUp = 0x032459;
    public const uint CmdChatDown = 0x03245A;
    public const string Tag = "[Tianji]BP-";

    public static byte[] ChatBody(uint toQq, string text)
    {
        var t = Encoding.ASCII.GetBytes(text);
        var ms = new MemoryStream();
        ms.WriteByte(0x08); WriteVarint(ms, toQq);
        ms.WriteByte(0x12); WriteVarint(ms, (ulong)t.Length); ms.Write(t);
        return ms.ToArray();
    }

    /// <summary>下行私聊：发信人 QQ、昵称、正文。不是这个格式返回 false。</summary>
    public static bool TryParseChat(byte[] body, out uint fromQq, out string nick, out string text)
    {
        fromQq = 0; nick = ""; text = "";
        var f = Fields(body);
        if (f is null) return false;
        foreach (var (no, v, bytes) in f)
        {
            if (no == 1 && bytes is null) fromQq = (uint)v;
            else if (no == 2 && bytes is not null) nick = Gbk(bytes);
            else if (no == 4 && bytes is not null) text = Encoding.ASCII.GetString(bytes);
        }
        return fromQq != 0 && text.Length > 0;
    }

    /// <summary>
    /// 上行回执：ok=送达；失败时 reason 是服务端给的话（可能为空）。
    /// 外层 = { 1: { 1: code, 2: 原因 GBK }, 2: status }。只看内层 code：0 = 送达，非 0 = 失败。
    ///   0A27 08 FF..01(-1) 12 1A「对方不在线，请稍后再试吧！」 1000 → 失败。
    ///   ⚠ 外层 status=1（0A04080012001001）**不是失败**：11-02 11:07:53 发起方的邀请回执就是 …1001，对方照样收到了邀请
    ///   （tianji1 11:07:53.139 recruit recv msg=Invite）。11-01 把它当失败，导致接收方点「是」后 BP 窗口被当场关掉。
    /// </summary>
    public static bool TryParseAck(byte[] body, out bool ok, out string reason)
    {
        ok = false; reason = "";
        var outer = Fields(body);
        if (outer is null) return false;
        bool seen = false;
        long code = 0;
        ulong status = 0;
        foreach (var (no, v, bytes) in outer)
        {
            if (no == 2 && bytes is null) status = v;
            if (no != 1 || bytes is null) continue;
            var inner = Fields(bytes);
            if (inner is null) return false;
            seen = true;
            foreach (var (ino, iv, ib) in inner)
            {
                if (ino == 1 && ib is null) code = (long)iv;
                else if (ino == 2 && ib is { Length: > 0 }) reason = Gbk(ib);
            }
        }
        if (!seen) return false;
        ok = code == 0;   // status 不参与判定（见上）
        _ = status;
        return true;
    }

    public static bool IsOurs(string text) => text.StartsWith(Tag, StringComparison.Ordinal);

    /// <summary>缓冲里是不是有天机 BP 暗号（给 SocketTap 判断要不要瞒着游戏）。</summary>
    public static bool BodyHasTag(byte[] body)
    {
        var tag = Encoding.ASCII.GetBytes(Tag);
        return body.AsSpan().IndexOf(tag) >= 0;
    }

    // ---- 极简 protobuf：只认 varint(0) 与 length-delimited(2) ----
    private static List<(int No, ulong V, byte[]? Bytes)>? Fields(byte[] b)
    {
        var list = new List<(int, ulong, byte[]?)>();
        int i = 0;
        while (i < b.Length)
        {
            if (!ReadVarint(b, ref i, out var key)) return null;
            int no = (int)(key >> 3), wt = (int)(key & 7);
            if (wt == 0) { if (!ReadVarint(b, ref i, out var v)) return null; list.Add((no, v, null)); }
            else if (wt == 2)
            {
                if (!ReadVarint(b, ref i, out var len) || len > (ulong)(b.Length - i)) return null;
                list.Add((no, 0, b.AsSpan(i, (int)len).ToArray()));
                i += (int)len;
            }
            else return null;
        }
        return list;
    }

    private static bool ReadVarint(byte[] b, ref int i, out ulong v)
    {
        v = 0;
        for (int s = 0; s < 64 && i < b.Length; s += 7)
        {
            byte x = b[i++];
            v |= (ulong)(x & 0x7F) << s;
            if ((x & 0x80) == 0) return true;
        }
        return false;
    }

    private static void WriteVarint(Stream s, ulong v)
    {
        while (v >= 0x80) { s.WriteByte((byte)(v | 0x80)); v >>= 7; }
        s.WriteByte((byte)v);
    }

    private static string Gbk(byte[] b)
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);   // .NET 里 GBK 要先注册（重复注册无害）
            return Encoding.GetEncoding(936).GetString(b);
        }
        catch { return Encoding.UTF8.GetString(b); }
    }
}

/// <summary>暗号里的一条信令。</summary>
public enum RecruitMsg { Invite, Accept, Decline, Ban, Pick, Cancel }

public static class RecruitText
{
    public static string Make(RecruitMsg m, int id = 0) => m switch
    {
        RecruitMsg.Ban => $"{RecruitWire.Tag}Ban({id})",
        RecruitMsg.Pick => $"{RecruitWire.Tag}Pick({id})",
        RecruitMsg.Invite when id != 0 => $"{RecruitWire.Tag}Invite({id})",   // id = 赛制（1 = 魔力赛制）；0 省略，兼容旧版
        _ => RecruitWire.Tag + m,
    };

    public static bool TryParse(string text, out RecruitMsg m, out int id)
    {
        m = default; id = 0;
        if (!RecruitWire.IsOurs(text)) return false;
        var s = text[RecruitWire.Tag.Length..];
        int p = s.IndexOf('(');
        var name = p < 0 ? s : s[..p];
        if (!Enum.TryParse(name, out m) || !Enum.IsDefined(m)) return false;
        if (m is RecruitMsg.Ban or RecruitMsg.Pick)
        {
            if (p < 0 || !s.EndsWith(')') || !int.TryParse(s[(p + 1)..^1], out id)) return false;
        }
        else if (m == RecruitMsg.Invite && p >= 0)
        {
            if (!s.EndsWith(')') || !int.TryParse(s[(p + 1)..^1], out id)) return false;
        }
        return true;
    }
}

/// <summary>
/// 一局 BP 的状态（纯逻辑，单机 / 联机共用）。A = 发起方（单机时两边都是自己）。
/// </summary>
public sealed class RecruitBoard
{
    public const int PerSide = 6;
    public const int MinId = 2000, MaxId = 4000;
    public const int StepSeconds = 60;

    /// <summary>
    /// 候选列表「常用」段：天梯常见的 39 只。按这个顺序排在最前。
    /// </summary>
    public static readonly int[] Common =
    {
        3220, 3266, 2980, 3219, 3277, 3018, 2768, 2585, 3226, 2531, 2810, 3262, 3297, 2315, 3308, 3316, 3172, 2665, 2629, 3317,
        3362, 2962, 3171, 2456, 3004, 3039, 2297, 2920, 3306, 2949, 3092, 3294, 3159, 3174, 2631, 3361, 3309, 3285, 2449,
    };

    /// <summary>
    /// 2026-11-02 用户：比赛式 BP，保证公平。A = 红方（发起方 / 单机红方），B = 蓝方。
    /// 禁用阶段红方先：红1 → 蓝2 → 红2 → 蓝2 → 红2 → 蓝2 → 红1；
    /// 选择阶段蓝方先（禁用后手的一方拿选择先手）：蓝1 → 红2 → 蓝2 → 红2 → 蓝2 → 红2 → 蓝1。每方禁 6 选 6。
    /// </summary>
    public static readonly bool[] BanOrderA  = { true, false, false, true, true, false, false, true, true, false, false, true };
    public static readonly bool[] PickOrderA = { false, true, true, false, false, true, true, false, false, true, true, false };
    /// <summary>旧名（单测 / 外部引用兼容）：= 禁用阶段顺序。</summary>
    public static bool[] SnakeA => BanOrderA;
    public const int PhaseSteps = 12;

    // ---------------- 魔力赛制（每队魔力 ≤ 16；表里没有的宠物 = 1）----------------
    // 2026-11-02 用户给的官方「宠物魔力说明」截图，名字已逐个对上 spirits.json（只取 2000~4000 的本体编号）。
    public const int MagicCap = 16;
    public static readonly IReadOnlyDictionary<int, int> MagicTable = new Dictionary<int, int>
    {
        // 5 魔力
        [3092] = 5, // 海芙约忒
        [3172] = 5, // 巴哈姆特
        // 4 魔力
        [2928] = 4, // 美狄亚
        [2962] = 4, // 诺格佩勒
        [2810] = 4, // 圣湮伊莱娜
        [2585] = 4, // 破晓凯瑞尔
        [3019] = 4, // 戮影龙皇
        [2920] = 4, // 伊瑟拉
        [3152] = 4, // 翡翠皇后
        [3262] = 4, // 弥迹辛西娅
        [3362] = 4, // 塞勒姆
        // 3 魔力
        [3124] = 3, // 御械女帝
        [3081] = 3, // 青钟翾狐
        [3039] = 3, // 圣裁战龙王
        [3018] = 3, // 云举瑶鹿
        [2949] = 3, // 煌明火王
        [2930] = 3, // 雪莉再生机
        [2030] = 3, // 乾镜双凤
        [3159] = 3, // 砾尊狂狮
        [3138] = 3, // 赫苏
        [3117] = 3, // 谟玛乌图
        [2889] = 3, // 凌羽圣翼王
        [2456] = 3, // 混沌石王
        [2371] = 3, // 踏云蹦影
        [2862] = 3, // 噬元械龙
        [2696] = 3, // 汐纱水王
        [2368] = 3, // 光之雪莉
        [2379] = 3, // 幻鸩毒王
        [2606] = 3, // 如意毒王
        [2376] = 3, // 紫薇莨儿
        [2377] = 3, // 堇楹仙子
        [2378] = 3, // 蔓羽毒后
        [2302] = 3, // 龙之飞儿
        [2466] = 3, // 小小飞儿
        [3095] = 3, // 沌之飞儿
        [2824] = 3, // 光明孔雀女王
        [3201] = 3, // 卡利俄珀
        [2396] = 3, // 圣萌王者
        [3164] = 3, // 阿尔贝西
        [2689] = 3, // 革凡普王
        [2315] = 3, // 朝曦冰夕
        [3219] = 3, // 伊西希斯
        [3226] = 3, // 安麦伦
        [3220] = 3, // 钧霆奥德诺
        [3244] = 3, // 俄尔普斯
        [3266] = 3, // 琴澜鸣鹤
        [3285] = 3, // 希柯莉
        [3316] = 3, // 乾坤武圣
        [3308] = 3, // 艾莉丝贝斯
        [3309] = 3, // 赛诺拉斯
        [3338] = 3, // 墨菲斯
        [3361] = 3, // 赑瑞玄龟
        [3380] = 3, // 泷景
        [3407] = 3, // 厄影潘多拉
        [3409] = 3, // 艾克斯菲特
        [3422] = 3, // 伊里斯
        [3423] = 3, // 伊莉斯
        // 2 魔力
        [3144] = 2, // 霆霓
        [3116] = 2, // 钢铁加鲁鲁兽
        [3103] = 2, // 战斗暴龙兽
        [3031] = 2, // 灵瑞朱雀
        [2908] = 2, // 史小韵
        [2825] = 2, // 暗黑孔雀女王
        [2661] = 2, // 凯路斯
        [2559] = 2, // 辉月土王
        [2549] = 2, // 天极圣雷王
        [2449] = 2, // 圣灵草王
        [3139] = 2, // 渚雷
        [2980] = 2, // 寂夜魔王
        [2806] = 2, // 破启幽王
        [2768] = 2, // 战钺蟠龙
        [2419] = 2, // 蹦天御尊
        [2427] = 2, // 艾瑟丽贝
        [2297] = 2, // 普之舜舜
        [2717] = 2, // 禁之舜舜
        [2060] = 2, // 柴可司机
        [2344] = 2, // 立春
        [2991] = 2, // 桃夭
        [3036] = 2, // 吉禄豪炎
        [2402] = 2, // 豪炎战神
        [3174] = 2, // 凝魂恶豹
        [2528] = 2, // 灵息帕尔
        [2811] = 2, // 溯夜帕尔
        [2956] = 2, // 西塔尔
        [3225] = 2, // 炜煌雷诺
        [3260] = 2, // 玄光锦瑶
        [3277] = 2, // 螣岚
        [3297] = 2, // 华魇萌少
        [3298] = 2, // 戟叶蓼
        [3330] = 2, // 破东风孔明
        [3332] = 2, // 独角金颀
        [3355] = 2, // 瑟雷纳斯
        [3374] = 2, // 拂影游侠
        [3392] = 2, // 玄光锦瑶·昭愿
        [3432] = 2, // 姝绒
        [3402] = 2, // 圣萌王者·金冕
    };
    public static int Magic(int id) => MagicTable.TryGetValue(id, out var m) ? m : 1;

    /// <summary>不可同时参赛（同一队最多一只）——同一张截图第三节。</summary>
    public static readonly int[][] ExclusiveGroups =
    {
        new[] { 2060, 2297, 2717, 2344, 2991 },   // 柴可司机、普之舜舜、禁之舜舜、立春、桃夭
        new[] { 2376, 2377, 2378, 2379, 2606 },   // 紫薇莨儿、堇楹仙子、蔓羽毒后、幻鸩毒王、如意毒王
        new[] { 2315, 2431, 2190, 2371, 2928, 3338 },   // 朝曦冰夕、圣域白狐、夜礼伊芙、踏云蹦影、美狄亚、墨菲斯
        new[] { 3422, 3423 },   // 伊里斯、伊莉斯
    };

    public readonly List<int> BanA = new(), BanB = new(), PickA = new(), PickB = new();
    public int Step { get; private set; }               // 0..23；24 = 完成
    public bool MagicMode { get; init; }
    public bool Done => Step >= 2 * PhaseSteps;
    public bool IsBanPhase => Step < PhaseSteps;
    public bool TurnIsA => !Done && (IsBanPhase ? BanOrderA[Step] : PickOrderA[Step - PhaseSteps]);

    /// <summary>当前这一手（同一方连续的几步）：第几只 / 共几只。</summary>
    public (int Index, int Count) TurnRun
    {
        get
        {
            if (Done) return (0, 0);
            var order = IsBanPhase ? BanOrderA : PickOrderA;
            int i = Step % PhaseSteps, a = i, b = i;
            while (a > 0 && order[a - 1] == order[i]) a--;
            while (b < PhaseSteps - 1 && order[b + 1] == order[i]) b++;
            return (i - a + 1, b - a + 1);
        }
    }

    public bool Used(int id) => BanA.Contains(id) || BanB.Contains(id) || PickA.Contains(id) || PickB.Contains(id);

    public static bool InPool(int id) => id >= MinId && id <= MaxId;

    public int TeamMagic(bool sideA) => (sideA ? PickA : PickB).Sum(Magic);

    /// <summary>这一步 id 能不能走；不能就返回原因（候选列表置灰 + 悬停提示用同一个函数）。</summary>
    public string? Check(bool sideA, int id)
    {
        if (Done) return "BP 已经结束";
        if (!InPool(id)) return $"编号 {id} 不在候选范围（{MinId}~{MaxId}）";
        if (Used(id)) return "已经被禁 / 选过了";
        if (IsBanPhase) return null;
        var team = sideA ? PickA : PickB;
        foreach (var g in ExclusiveGroups)
            if (g.Contains(id) && team.FirstOrDefault(g.Contains) is var mate && mate != 0)
                return "不可同时参赛：本队已有同组宠物 #" + mate;
        if (MagicMode)
        {
            int left = PerSide - team.Count - 1;   // 这只之后还要选几只（每只至少 1 魔力）
            int total = TeamMagic(sideA) + Magic(id);
            if (total + left > MagicCap)
                return $"超出魔力上限：本队 {TeamMagic(sideA)} + 这只 {Magic(id)}，还要留 {left} 只的位置（上限 {MagicCap}）";
        }
        return null;
    }

    /// <summary>当前这步由 sideA 走 id；不合法返回原因。</summary>
    public string? Apply(bool sideA, RecruitMsg kind, int id)
    {
        if (Done) return "BP 已经结束";
        if (sideA != TurnIsA) return "还没轮到这一方";
        if (kind != (IsBanPhase ? RecruitMsg.Ban : RecruitMsg.Pick)) return IsBanPhase ? "现在是禁用阶段" : "现在是选择阶段";
        if (Check(sideA, id) is { } why) return why;
        (IsBanPhase ? (sideA ? BanA : BanB) : (sideA ? PickA : PickB)).Add(id);
        Step++;
        return null;
    }

    public string StepText(bool meIsA, bool solo)
    {
        if (Done) return "BP 完成";
        var (i, n) = TurnRun;
        string side = TurnIsA ? "红方" : "蓝方";
        string who = solo ? side : side + (TurnIsA == meIsA ? "（你）" : "（对方）");
        return $"Step {Step % PhaseSteps + 1}/12 · {who} · {(IsBanPhase ? "禁用" : "选择")}第 {i}/{n} 只";
    }
}
