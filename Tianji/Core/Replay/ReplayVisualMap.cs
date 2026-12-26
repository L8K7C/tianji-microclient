using System.Buffers.Binary;
using Tianji.Core.Combat;

namespace Tianji.Core.Replay;

internal static class ReplayVisualMap
{
    internal static byte Normalize(int value)
    {
        int mode=value&0xf9;
        if((mode&0x18)>8)mode&=~0x18;
        if((mode&0x60)>64)mode&=~0x60;
        return (byte)mode;
    }
    internal static ReplayPlan Apply(ReplayPlan plan,int start,int configured) => Apply(plan,start,configured,out _);

    internal static ReplayPlan Apply(ReplayPlan plan,int start,int configured,out int originalEffectsOnStall)
    {
        byte mode=Normalize(configured);
        originalEffectsOnStall = 0;
        if((mode&1)!=0)return plan;
        if(start<0||start>=plan.Steps.Count||plan.Steps[start].Cmd!=ReplayPlan.CmdStart)
            throw new CombatDecodeException("回放开战位置无效");
        byte[] original=plan.Steps[start].Body;
        // 完整解码负责拒绝截断资料；偏移用wire字符串字节长度，不能使用昵称字符数。
        var parsed=CombatCodec.DecodeStartResponse(original);
        if(parsed.Code.Code!=0)throw new CombatDecodeException("回放开战帧失败，不能更改显示模式");
        if ((mode & 0x60) == 0 && parsed.MyInfo.CombatEfType is 2 or 3)
            originalEffectsOnStall = parsed.MyInfo.CombatEfType;
        var reader=new CombatReader(original);CombatCodec.ReadReturnCode(reader);reader.U8();reader.U8();
        int own=reader.Position;CombatCodec.ReadObjCombatInfo(reader);
        int offset=own+7+BinaryPrimitives.ReadUInt16BigEndian(original.AsSpan(own+5));
        var output=(byte[])original.Clone();output[offset]=(byte)((original[offset]&7)|(mode&0xf8));
        var steps=plan.Steps.ToArray();steps[start]=steps[start] with{Body=output};return new(steps);
    }
}
