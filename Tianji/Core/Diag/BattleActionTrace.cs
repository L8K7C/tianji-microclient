using System.Buffers.Binary;

namespace Tianji.Core.Diag;

/// <summary>仅本机数字诊断，不接回放上传管线，不回调战斗状态、不记录账号或整包。</summary>
internal static class BattleActionTrace
{
    private static long _next;
    private static bool Traced(uint cmd)=>cmd is 0x0B0001 or 0x0B0002 or 0x0B0003 or 0x0B0006 or 0x0B0519 or 0x0B0652 or 0x0B066E;
    internal static void Native(Adf.Frame frame)
    {
        if(!ClientDiagnostics.Enabled||!Traced(frame.Head.CmdId))return;
        try
        {
            bool action=frame.Head.CmdId==0x0B0003&&frame.Body.Length>=6;
            ClientDiagnostics.Record("battle_action_request",ClientDiagnostics.Fields(
                ("operation",Interlocked.Increment(ref _next)),("origin","flash_iat"),("phase","before_native_send"),
                ("command",frame.Head.CmdId),("serial",frame.Head.Serial),
                ("type",action?(int?)frame.Body[0]:null),("index",action?(int?)frame.Body[1]:null),
                ("value",action?(uint?)BinaryPrimitives.ReadUInt32BigEndian(frame.Body.AsSpan(2)):null)));
        }
        catch { }
    }
    internal static void Written(byte[] bytes,int written,string origin)
    {
        if(!ClientDiagnostics.Enabled)return;
        try
        {
            long operation=Interlocked.Increment(ref _next);int offset=0,ordinal=0;
            while(offset+Adf.HeadLen<=bytes.Length)
            {
                var frame=bytes.AsSpan(offset);
                if(frame[0]!=0x95||frame[1]!=0x27)break;
                int length=Adf.HeadLen+BinaryPrimitives.ReadUInt16BigEndian(frame[18..]);
                if(length>frame.Length)break;
                uint cmd=BinaryPrimitives.ReadUInt32BigEndian(frame[4..]);
                if(Traced(cmd))
                {
                    bool action=cmd==0x0B0003&&length>=Adf.HeadLen+6;
                    int actual=Math.Clamp(written-offset,0,length);
                    ClientDiagnostics.Record("battle_action_write",ClientDiagnostics.Fields(
                        ("operation",operation),("origin",origin),("ordinal",ordinal),("command",cmd),
                        ("serial",BinaryPrimitives.ReadUInt32BigEndian(frame[12..])),
                        ("requestedBytes",length),("writtenBytes",actual),("complete",actual==length),
                        ("type",action?(int?)frame[20]:null),("index",action?(int?)frame[21]:null),
                        ("value",action?(uint?)BinaryPrimitives.ReadUInt32BigEndian(frame[22..]):null)));
                }
                offset+=length;ordinal++;
            }
        }
        catch { }
    }
}
