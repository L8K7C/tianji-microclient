namespace Tianji.Core.Combat;

/// <summary>只读出招凭证：本地请求与成功 ack 配对，不发送帧、不改变 PP 或任何战斗权限。</summary>
internal sealed class ContinuationActionEvidence
{
    private readonly record struct Request(uint Round,byte Index,int Slot,uint Skill);
    private Request? _pending, _accepted, _lastRequested;

    internal void Reset() { _pending=null; _accepted=null; _lastRequested=null; }
    internal void Requested(uint round,byte index,int slot,uint skill)
    {
        _pending=_lastRequested=new(round,index,slot,skill);
        // 同轮改选后不能继续使用此前那份回执。
        _accepted=null;
    }
    internal void Acknowledged(uint currentRound,uint decisionRound,byte type,byte index,int slot,uint skill)
    {
        if(_pending is not{} request)return;
        _pending=null;
        // 同轮结算分包可以先于ack到达；仍绑定请求原轮，绝不挪给下一轮。
        if(type==1&&(request.Round==decisionRound||request.Round==currentRound)
            &&request.Index==index&&request.Slot==slot&&request.Skill==skill)
            _accepted=request;
    }
    internal bool Matches(uint round,byte index,uint skill)=>
        _accepted is{} request&&request.Round==round&&request.Index==index&&request.Skill==skill;
    internal bool ConfirmedOtherSkill(uint round, byte index, uint skill) =>
        _accepted is {} request && request.Round == round && request.Index == index && request.Skill != skill;
    internal bool RequestedOtherSkill(uint round, byte index, uint skill) =>
        _lastRequested is {} request && request.Round == round && request.Index == index && request.Skill != skill;
    internal bool HasSelection(uint round, byte index, uint skill) =>
        Matches(round, index, skill) || _lastRequested is {} request && request.Round == round
            && request.Index == index && request.Skill == skill;
    internal void Leave(byte index)
    {
        if(_pending?.Index==index)_pending=null;
        if(_accepted?.Index==index)_accepted=null;
        if(_lastRequested?.Index==index)_lastRequested=null;
    }
}
