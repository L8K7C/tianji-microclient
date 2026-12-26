using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Tianji.Core.Behavior;

namespace Tianji.UI;

internal enum ReservedSkillResult { Unavailable, Clicked, Waiting, SelectionBarClosed, ActionChosen }

/// <summary>
/// 直接托管 Flash ActiveX（CLSID D27CDB6E-…），等价于原版 Qt 的 QAxWidget + loadMovie。
/// 不走 WebBrowser/IE：IE 在 file:// 和 localhost 都会拦 ActiveX，object 根本不会实例化。
/// 没有 interop 程序集，成员一律走 IDispatch 晚绑定。
/// </summary>
internal sealed class FlashHost : AxHost
{
    public const string Clsid = "D27CDB6E-AE6D-11cf-96B8-444553540000";

    public FlashHost() : base(Clsid) { }

    public override bool PreProcessMessage(ref Message msg)
    {
        if (msg.Msg == 0x0100) // WM_KEYDOWN，在 ActiveX 消费按键前交给主窗
        {
            var key = ModifierKeys | (Keys)msg.WParam.ToInt32();
            if (UiScaling.IsWindowScaleReset(key) && ProcessCmdKey(ref msg, key)) return true;
        }
        return base.PreProcessMessage(ref msg);
    }

    internal UiWorkMeter? WorkMeter { get; set; }
    internal Func<string, string>? ExternalCall { get; set; }
    private ConnectionPointCookie? _eventCookie;
    private FlashEventSink? _eventSink;
    internal string ExternalCallSinkError { get; private set; } = "";

    protected override void CreateSink()
    {
        if (_eventCookie is not null) return;
        try
        {
            _eventSink = new FlashEventSink(ReceiveFlashCall);
            _eventCookie = new ConnectionPointCookie(GetOcx(), _eventSink, typeof(IFlashEvents));
            ExternalCallSinkError = "";
        }
        catch (Exception e) { _eventSink = null; _eventCookie = null; ExternalCallSinkError = e.GetType().Name + " 0x" + e.HResult.ToString("X8"); }
    }
    protected override void DetachSink()
    {
        try { _eventCookie?.Disconnect(); } catch { }
        _eventCookie = null; _eventSink = null;
    }
    private void ReceiveFlashCall(string request)
    {
        try { Tianji.Core.Diag.ClientTraceFiles.Flash("flash-call " + FlashExternalCall.Describe(request)); } catch { }
        string result = FlashExternalCall.NullResult;
        try { result = ExternalCall?.Invoke(request) ?? FlashExternalCall.NullResult; }
        catch { } // 请求含支付票据，不能写入诊断。
        Call("SetReturnValue", result); // 必须在当前FlashCall同步返回，平台号不能延迟到BeginInvoke。
    }

    private object? Ocx
    {
        get { try { return GetOcx(); } catch { return null; } }
    }

    public bool Set(string name, object value)
    {
        using var measure = WorkMeter?.Measure(UiWorkKind.FlashCall) ?? default;
        var ocx = Ocx;
        if (ocx is null) return false;
        try
        {
            ocx.GetType().InvokeMember(name, BindingFlags.SetProperty, null, ocx, new[] { value });
            return true;
        }
        catch { return false; }
    }

    public bool Call(string name, params object[] args)
    {
        using var measure = WorkMeter?.Measure(UiWorkKind.FlashCall) ?? default;
        var ocx = Ocx;
        if (ocx is null) return false;
        try
        {
            ocx.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, ocx, args);
            return true;
        }
        catch { return false; }
    }

    public object? Get(string name)
    {
        using var measure = WorkMeter?.Measure(UiWorkKind.FlashCall) ?? default;
        var ocx = Ocx;
        if (ocx is null) return null;
        try { return ocx.GetType().InvokeMember(name, BindingFlags.GetProperty, null, ocx, null); }
        catch { return null; }
    }

    public bool Ready => Ocx is not null;

    /// <summary>调用返回值的 COM 方法（PercentLoaded / IsPlaying 这类是方法，不是属性）。</summary>
    public object? Invoke(string name, params object[] args)
    {
        using var measure = WorkMeter?.Measure(UiWorkKind.FlashCall) ?? default;
        var ocx = Ocx;
        if (ocx is null) return null;
        try { return ocx.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, ocx, args); }
        catch { return null; }
    }

    public int PercentLoaded()
    {
        var v = Invoke("PercentLoaded");
        return v is null ? -1 : int.TryParse(v.ToString(), out var p) ? p : -1;
    }

    public bool IsPlaying() => Invoke("IsPlaying") is { } v && v.ToString() == "True";

    public double? SamplePlaybackFps() => InvokeNumber("tianjiSample");
    public bool PlaybackBridgeReady() => InvokeNumber("tianjiPlaybackReady") == 3;
    public NativeNavigationHealth? ReadNativeNavigationHealth()
    {
        const string xml = "<invoke name=\"tianjiNativeNavigationV4\" returntype=\"xml\"><arguments/></invoke>";
        if (Invoke("CallFunction", xml) is not string { Length: 26 } result
            || !result.StartsWith("<string>", StringComparison.Ordinal)
            || !result.EndsWith("</string>", StringComparison.Ordinal)) return null;
        return NativeNavigationHealth.TryParse(result[8..^9], out var health) ? health : null;
    }
    public bool? IsBattlePlaybackLocked() => InvokeNumber("tianjiBattleState") switch
    {
        0 => false,
        1 => true,
        _ => null
    };
    public bool TrySetSceneFrameRate(int rate) => InvokeNumber("tianjiSceneFrameRate", rate) == rate;
    public bool TrySetPlaybackSpeed(decimal factor) => InvokeNumber("tianjiSpeed", factor) is > 0;
    public bool TrySetBattlePlaybackSpeed(decimal factor) =>
        InvokeNumber("tianjiBattleSpeed", factor) is > 0 && ReadPlaybackState() is { } state &&
        Math.Abs(state.BattleFactor - factor) < 0.001m;
    public bool TryClearMiniLoading() => InvokeNumber("tianjiClearMiniLoading") == 1;
    internal bool SupportsReservedSkill() => InvokeNumber("tianjiReservedSkillV1") == 3;
    internal bool SupportsReservedSwap() => InvokeNumber("tianjiReservedActionV2") == 3;

    internal bool ShowReplaySkillPress(int spiritIndex, int skillSlot)
    {
        string xml = FormattableString.Invariant($"<invoke name=\"tianjiReplaySkillPressV1\" returntype=\"xml\"><arguments><number>{spiritIndex}</number><number>{skillSlot}</number></arguments></invoke>");
        return Invoke("CallFunction", xml) is "<number>1</number>";
    }

    internal bool ShowReplaySwap(int from, int to, int phase)
    {
        string xml = FormattableString.Invariant($"<invoke name=\"tianjiReplaySwapV1\" returntype=\"xml\"><arguments><number>{from}</number><number>{to}</number><number>{phase}</number></arguments></invoke>");
        return Invoke("CallFunction", xml) is "<number>1</number>";
    }

    internal bool TryRestoreReplayEffects(int mode) => InvokeNumber("tianjiRestoreReplayEffectsV1", mode) == 1;

    internal ReservedSkillResult ClickReservedAction(uint mine, uint rival, uint round, int index, ushort skill, int swapIndex, uint targetSpecies)
    {
        string callback = swapIndex == 0 ? "tianjiReservedSkillV1" : "tianjiReservedActionV2";
        string target = swapIndex == 0 ? "" : FormattableString.Invariant($"<number>{swapIndex}</number><number>{targetSpecies}</number>");
        string xml = FormattableString.Invariant($"<invoke name=\"{callback}\" returntype=\"xml\"><arguments><number>{mine}</number><number>{rival}</number><number>{round}</number><number>{index}</number><number>{skill}</number>{target}</arguments></invoke>");
        return Invoke("CallFunction", xml) switch
        {
            "<number>1</number>" => ReservedSkillResult.Clicked,
            "<number>2</number>" => ReservedSkillResult.Waiting,
            "<number>4</number>" => ReservedSkillResult.SelectionBarClosed,
            "<number>5</number>" => ReservedSkillResult.ActionChosen,
            _ => ReservedSkillResult.Unavailable
        };
    }

    public bool? SetHostBattleState(bool? state) => InvokeNumber("tianjiHostBattleState", state is null ? -1m : state.Value ? 1m : 0m) switch
    {
        0 => false,
        1 => true,
        _ => null
    };


    public bool TrySetBattleArtwork(string url) => TrySetString("tianjiSetBattleArtwork", url);
    public double? ReadBattleArtworkStatus() => InvokeNumber("tianjiBattleArtworkStatus");
    public bool TrySetStaticBackground(string url) => TrySetString("tianjiSetStaticBackground", url);
    public double? ReadStaticBackgroundStatus() => InvokeNumber("tianjiStaticBackgroundStatus");

    private bool TrySetString(string callback, string value)
    {
        var request = new XElement("invoke", new XAttribute("name", callback),
            new XAttribute("returntype", "xml"), new XElement("arguments", new XElement("string", value)));
        return Invoke("CallFunction", request.ToString(SaveOptions.DisableFormatting)) is string result &&
            result == "<number>1</number>";
    }

    public FlashPlaybackState? ReadPlaybackState()
    {
        const string xml = "<invoke name=\"tianjiPlaybackState\" returntype=\"xml\"><arguments/></invoke>";
        if (Invoke("CallFunction", xml) is not string { Length: <= 384 } result) return null;
        try
        {
            var element = XElement.Parse(result);
            return element.Name.LocalName == "string" && FlashPlaybackState.TryParse(element.Value, out var state) ? state : null;
        }
        catch { return null; }
    }
    public FlashSessionRenewal? ReadSessionRenewal(out bool unavailable)
    {
        const string xml = "<invoke name=\"tianjiSessionRenewal\" returntype=\"xml\"><arguments/></invoke>";
        var reply = Invoke("CallFunction", xml);
        // 调用取不到结果与游戏明确返回空状态不同。后者可能表示账号或签名已经变化。
        unavailable = reply is null;
        if (reply is not string { Length: <= 256 } result) return null;
        try
        {
            var element = XElement.Parse(result);
            return element.Name.LocalName == "string" && FlashSessionRenewal.TryParse(element.Value, out var state) ? state : null;
        }
        catch { return null; }
    }

    public FlashPerformanceSample? ReadPerformanceSample()
    {
        const string xml = "<invoke name=\"tianjiHealth\" returntype=\"xml\"><arguments/></invoke>";
        if (Invoke("CallFunction", xml) is not string { Length: <= 512 } result) return null;
        try
        {
            var element = XElement.Parse(result);
            return element.Name.LocalName == "string" && FlashPerformanceSample.TryParse(element.Value, out var sample) ? sample : null;
        }
        catch { return null; }
    }

    public (string Name, int AgeMs)[]? ReadCombatEvents()
    {
        const string xml = "<invoke name=\"tianjiCombatEvents\" returntype=\"xml\"><arguments/></invoke>";
        if (Invoke("CallFunction", xml) is not string { Length: <= 2048 } result) return null;
        try
        {
            var element = XElement.Parse(result);
            if (element.Name.LocalName != "string") return null;
            var fields = element.Value.Split('|');
            if (fields.Length > 49 || fields[0] != "1") return null;
            var events = new (string, int)[fields.Length - 1];
            for (int i = 1; i < fields.Length; i++)
            {
                var field = fields[i];
                int split = field.IndexOf(':');
                if (split < 1 || !int.TryParse(field.AsSpan(split + 1), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int age) || age > 120_000) return null;
                var name = field[..split];
                if (name is not ("BTS_END" or "STB_END" or "APPEAR_END" or "ATTACK_HIT" or "ATTACK_END" or
                    "MAGIC_START" or "MAGIC_END" or "MISS_END" or "MISS_RESUMED" or "UNDER_ATTACK_END" or "BEAT_DOWN_END" or
                    "DEAD_END" or "EATTACK_HIT" or "EATTACK_END" or "ESCAES_END" or "EMAGIC_FOCUS_END" or
                    "EMAGIC_HIT" or "EMAGIC_END")) return null;
                events[i - 1] = (name, age);
            }
            return events;
        }
        catch { return null; }
    }

    public CombatStateObservation? ReadCombatStateProbe()
    {
        const string xml = "<invoke name=\"tianjiCombatStateProbeV1\" returntype=\"xml\"><arguments/></invoke>";
        return Invoke("CallFunction", xml) is string result && CombatStateObservation.TryParseCallback(result, out var observation)
            ? observation : null;
    }

    internal bool TryRestoreRivalVisual(uint round, uint rival, int slot, uint species)
    {
        string xml = FormattableString.Invariant($"<invoke name=\"tianjiRestoreRivalVisualV1\" returntype=\"xml\"><arguments><number>{round}</number><number>{rival}</number><number>{slot}</number><number>{species}</number></arguments></invoke>");
        return Invoke("CallFunction", xml) is "<number>1</number>";
    }

#if TIANJI_COMBAT_STALL_REVIEW
    internal (string Source, uint DeclaredSwfLength)? ReadCombatStallReview()
    {
        const string xml = "<invoke name=\"tianjiCombatStallReviewV1\" returntype=\"xml\"><arguments/></invoke>";
        if (Invoke("CallFunction", xml) is not string { Length: <= 48 } result
            || !result.StartsWith("<string>", StringComparison.Ordinal)
            || !result.EndsWith("</string>", StringComparison.Ordinal)) return null;
        string body = result[8..^9];
        if (body is "bound" or "unavailable") return (body, 0);
        int split = body.IndexOf('|');
        if (split < 1 || body[..split] is not ("private" or "unknown")
            || !uint.TryParse(body.AsSpan(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out uint length)
            || length is < 8 or > 16 * 1024 * 1024) return null;
        return (body[..split], length);
    }
#endif

    public bool? AreBattleVisualsStandard() => InvokeNumber("tianjiCombatVisualMode") switch
    {
        0 => false,
        1 => true,
        _ => null
    };

    private double? InvokeNumber(string callback, decimal? argument = null)
    {
        string arg = argument is { } value ? $"<number>{value.ToString(CultureInfo.InvariantCulture)}</number>" : "";
        string xml = $"<invoke name=\"{callback}\" returntype=\"xml\"><arguments>{arg}</arguments></invoke>";
        if (Invoke("CallFunction", xml) is not string result || !result.StartsWith("<number>", StringComparison.Ordinal)
            || !result.EndsWith("</number>", StringComparison.Ordinal)) return null;
        return double.TryParse(result.AsSpan(8, result.Length - 17), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            && double.IsFinite(number) && number >= 0 ? number : null;
    }

    /// <summary>与原版一致：先给 FlashVars，再让 Movie 触发加载；不行再退回 LoadMovie。</summary>
    public string LoadMovie(string url, string flashVars)
    {
        TryLoadMovie(url, flashVars, out string log);
        return log;
    }

    /// <summary>只有Movie属性或LoadMovie调用被控件接受，才可释放仍活着的旧资源。</summary>
    public bool TryLoadMovie(string url, string flashVars, out string log)
    {
        bool varsReady = Set("FlashVars", flashVars);
        log = "varsProp=" + varsReady;
        if (!varsReady) return false; // 不能带旧实例的Nonce、scene或configBase启动新Movie。
        bool accepted = Set("Movie", url);
        log += " movieProp=" + accepted;
        if (!accepted)
        {
            accepted = Call("LoadMovie", 0, url);
            log += " loadMovie=" + accepted;
        }
        log += " setVar=" + Call("SetVariable", "FlashVars", flashVars);
        return accepted;
    }
}

// 本机Flash64_34_0_0_325.ocx注册类型库验证的事件IID及DISPID，见本次DSH交接。
[ComVisible(true), Guid("D27CDB6D-AE6D-11cf-96B8-444553540000"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IFlashEvents
{
    [DispId(-609)] void OnReadyStateChange(int newState);
    [DispId(1958)] void OnProgress(int percentDone);
    [DispId(150)] void FSCommand([MarshalAs(UnmanagedType.BStr)] string command, [MarshalAs(UnmanagedType.BStr)] string args);
    [DispId(197)] void FlashCall([MarshalAs(UnmanagedType.BStr)] string request);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class FlashEventSink : StandardOleMarshalObject, IFlashEvents
{
    private readonly Action<string> _receive;
    internal FlashEventSink(Action<string> receive) => _receive = receive;
    public void OnReadyStateChange(int newState) { }
    public void OnProgress(int percentDone) { }
    public void FSCommand(string command, string args) { }
    public void FlashCall(string request) => _receive(request);
}
