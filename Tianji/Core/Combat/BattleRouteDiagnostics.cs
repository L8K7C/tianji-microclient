using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Tianji.Core.Combat;

// 只描述当前直连版观察到的对端。不能由对端地址推断进程是否另有监听端口。
internal static class BattleRouteDiagnostics
{
    internal static string ClassifyPeer(ReadOnlySpan<byte> address)
    {
        // Winsock sockaddr 的族用主机字节序，端口用网络字节序。
        if (address.Length < 4 || BinaryPrimitives.ReadUInt16BigEndian(address[2..]) == 0)
            return "unknown";
        IPAddress? peer = (AddressFamily)BinaryPrimitives.ReadUInt16LittleEndian(address) switch
        {
            AddressFamily.InterNetwork when address.Length >= 16 => new IPAddress(address[4..8]),
            AddressFamily.InterNetworkV6 when address.Length >= 28 => new IPAddress(address[8..24]),
            _ => null
        };
        if (peer is null) return "unknown";
        if (peer.IsIPv4MappedToIPv6) peer = peer.MapToIPv4();
        if (peer.Equals(IPAddress.Any) || peer.Equals(IPAddress.IPv6Any)) return "unknown";
        return IPAddress.IsLoopback(peer) ? "local_unknown" : "direct";
    }
}
