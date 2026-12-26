namespace Tianji.Core.Combat;

/// <summary>一次开局凭据；原生匹配会撤销旧例程凭据，租约本身不能认领玩家对局。</summary>
public sealed class RoutineBattleOrigin
{
    private readonly object _gate=new();
    private long _sequence,_routine;
    private bool _nativePending;
    private byte _type;
    private uint _rival,_account;
    public bool NativeOpeningPending { get { lock(_gate) return _nativePending; } }
    public static bool IsOpening(uint cmd)=>BattlePacketPolicy.Classify(cmd)==BattlePacketPolicy.Kind.Start;
    public long RoutineOpening(uint cmd,bool lease,byte type=0,uint rival=0,uint account=0)
    {lock(_gate){if(!IsOpening(cmd)||!lease||_nativePending)return 0;
        _type=type;_rival=rival;_account=account;return _routine=++_sequence;}}
    public long NativeOpening(uint cmd)
    {
        lock (_gate)
        {
            if (!IsOpening(cmd)) return 0;
            _nativePending = true;
            _routine = 0;
            return ++_sequence;
        }
    }

    // 仅在同一笔原生匹配的取消成功回执已核对后调用。取消请求本身不能解锁。
    public bool ConfirmCancellation(long opening)
    {
        lock (_gate)
        {
            if (!_nativePending || opening == 0 || opening != _sequence) return false;
            _nativePending = false;
            return true;
        }
    }
    public void Failed(long token)
    {lock(_gate){if(token!=0&&_routine==token)_routine=0;}}
    public void Release(){lock(_gate){_routine=0;}}
    public void Clear(){lock(_gate){_routine=0;_nativePending=false;}}
    public bool Consume(bool lease,byte type=0,uint rival=0,uint account=0)
    {lock(_gate){bool own=lease&&_routine>0&&!_nativePending&&_type==type
        &&(_rival==0||_rival==rival)&&_account==account;Clear();return own;}}
}
