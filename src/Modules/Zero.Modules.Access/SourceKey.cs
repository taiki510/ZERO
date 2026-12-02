using System.Net;
using System.Net.Sockets;

namespace Zero.Modules.Access;

/// <summary>
/// 回数の制限とロックの鍵にする接続元（docs/specs/authentication.md 12.2節「制限とロックの鍵にする接続元」）。
/// 接続元のアドレスから作り、文字列で受け渡さない。DB には <c>cidr</c> で入れる（12.9節の CHECK 制約と同じ形）。
/// <list type="bullet">
/// <item>IPv4 はそのアドレス（/32）。IPv4 を写した IPv6（<c>::ffff:a.b.c.d</c>）は IPv4 に戻してから /32。</item>
/// <item>IPv6 は上位64ビット（/64）。1台の端末や1つの回線が /64 を丸ごと使えるので、アドレスごとにすると接続元をいくらでも名乗れる。</item>
/// <item>分からない（null。試験の TestServer、Unix ソケット）は1つの鍵 <c>::/128</c>（実際の接続元にはならない値）。</item>
/// </list>
/// </summary>
internal readonly record struct SourceKey
{
    private SourceKey(IPNetwork network) => Network = network;

    /// <summary>鍵の範囲（/32、/64、または不明の ::/128）。</summary>
    public IPNetwork Network { get; }

    /// <summary>接続元が分からないときの鍵。</summary>
    public static SourceKey Unknown { get; } = new(new IPNetwork(IPAddress.IPv6None, 128));

    public static SourceKey From(IPAddress? address)
    {
        if (address is null)
        {
            return Unknown;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return new SourceKey(new IPNetwork(address, 32));
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            Array.Clear(bytes, 8, 8); // 下位64ビットを落とす
            return new SourceKey(new IPNetwork(new IPAddress(bytes), 64));
        }

        return Unknown;
    }

    /// <summary>DB に保存した値から戻す。12.9節の CHECK 制約の形（/32・/64・/128）以外は受け付けない。</summary>
    public static SourceKey FromStored(IPNetwork network)
    {
        var valid = (network.BaseAddress.AddressFamily == AddressFamily.InterNetwork && network.PrefixLength == 32)
                    || (network.BaseAddress.AddressFamily == AddressFamily.InterNetworkV6 && network.PrefixLength is 64 or 128);
        return valid ? new SourceKey(network) : throw new FormatException("接続元の鍵の形が正しくありません。");
    }

    public override string ToString() => Network.ToString();
}
