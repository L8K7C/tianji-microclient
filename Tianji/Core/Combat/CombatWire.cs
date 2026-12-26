using System.Buffers.Binary;
using System.Text;

namespace Tianji.Core.Combat;

/// <summary>
/// 战斗字符串编解码。原版 DEFINE.ReadString = u16 长度 + GB2312 字节
/// （game_swf/libs_plain_as/scripts/com/QQ/angel/net/DEFINE.as:230-234，CHARSET="gb2312" :59）。
/// </summary>
public static class CombatText
{
    public static readonly Encoding Gb;

    static CombatText()
    {
        Encoding enc;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            enc = Encoding.GetEncoding("GB18030");
        }
        catch
        {
            enc = Encoding.Latin1; // 极端降级：仅影响中文昵称显示，不影响字节布局
        }
        Gb = enc;
    }

    public static string Decode(ReadOnlySpan<byte> bytes) => Gb.GetString(bytes);
    public static byte[] Encode(string value) => Gb.GetBytes(value);
}

public sealed class CombatDecodeException : Exception
{
    public CombatDecodeException(string message) : base(message) { }
}

/// <summary>大端读；越界统一抛 <see cref="CombatDecodeException"/>（等价于原版 ByteArray 越界）。</summary>
public sealed class CombatReader
{
    private readonly byte[] _buffer;
    private readonly int _length;
    private readonly bool _littleEndian;
    private readonly byte[]? _reference;
    private int _pos;

    public CombatReader(byte[] buffer) { _buffer = buffer; _length = buffer.Length; }
    internal CombatReader(byte[] view, int length, byte[]? reference)
    {
        _buffer = view; _length = length; _littleEndian = true; _reference = reference;
    }

    public int Position => _pos;
    public int Remaining => _length - _pos;

    private void Need(int n)
    {
        if (n < 0 || n > Remaining)
            throw new CombatDecodeException($"need {n} byte(s) at {_pos}, remaining {Remaining}");
    }

    public byte U8()
    {
        Need(1);
        if (_reference != null && _buffer[_pos] != _reference[_pos]) throw new InvalidDataException($"native u8 at {_pos}");
        return _buffer[_pos++];
    }
    public sbyte I8() => unchecked((sbyte)U8());

    public ushort U16()
    {
        Need(2);
        var span = _buffer.AsSpan(_pos);
        var v = _littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);
        if (_reference != null && BinaryPrimitives.ReadUInt16BigEndian(_reference.AsSpan(_pos)) != v)
            throw new InvalidDataException($"native u16 at {_pos}");
        _pos += 2;
        return v;
    }

    public short I16() => unchecked((short)U16());

    public uint U32()
    {
        Need(4);
        var span = _buffer.AsSpan(_pos);
        var v = _littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);
        if (_reference != null && BinaryPrimitives.ReadUInt32BigEndian(_reference.AsSpan(_pos)) != v)
            throw new InvalidDataException($"native u32 at {_pos}");
        _pos += 4;
        return v;
    }

    public int I32() => unchecked((int)U32());

    public byte[] Bytes(int n)
    {
        Need(n);
        var v = _buffer.AsSpan(_pos, n).ToArray();
        if (_reference != null && !_reference.AsSpan(_pos,n).SequenceEqual(v))
            throw new InvalidDataException($"native bytes at {_pos}");
        _pos += n;
        return v;
    }

    /// <summary>u16 长度 + GB2312 字节（DEFINE.ReadString）。</summary>
    public string Str()
    {
        var n = U16();
        return CombatText.Decode(Bytes(n));
    }

    public void Skip(int n) { Need(n); _pos += n; }
}

/// <summary>大端写；与 <see cref="CombatReader"/> 对称。</summary>
public sealed class CombatWriter
{
    private readonly List<byte> _bytes = new(64);

    public int Length => _bytes.Count;

    public CombatWriter U8(byte v) { _bytes.Add(v); return this; }
    public CombatWriter I8(sbyte v) { _bytes.Add(unchecked((byte)v)); return this; }

    public CombatWriter U16(ushort v)
    {
        _bytes.Add((byte)(v >> 8));
        _bytes.Add((byte)v);
        return this;
    }

    public CombatWriter I16(short v) => U16(unchecked((ushort)v));

    public CombatWriter U32(uint v)
    {
        _bytes.Add((byte)(v >> 24));
        _bytes.Add((byte)(v >> 16));
        _bytes.Add((byte)(v >> 8));
        _bytes.Add((byte)v);
        return this;
    }

    public CombatWriter I32(int v) => U32(unchecked((uint)v));

    public CombatWriter Bytes(ReadOnlySpan<byte> v) { foreach (var b in v) _bytes.Add(b); return this; }

    public CombatWriter Str(string s)
    {
        var b = CombatText.Encode(s);
        U16((ushort)b.Length);
        return Bytes(b);
    }

    public byte[] ToArray() => _bytes.ToArray();
}
