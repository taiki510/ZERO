using System.Security.Cryptography;
using System.Text;

namespace Zero.Modules.FhirApi.Interchange;

/// <summary>
/// 名前から作る UUID（RFC 9562 の版5）。記録の Provenance の id を、書き出すたびに同じ値にするために使う（fhir-interchange.md 5.3）。
/// 版5の定義がハッシュに SHA-1 を使うので、このファイルだけを関門の試験（AuthDesignTests の ADR-0005 のハッシュの検査）の例外にしている。
/// 例外はこのファイルの中の決まった数の出現だけを許す。暗号の用途（鍵の導出・署名・HMAC など）のコードをここに足さない。
/// </summary>
internal static class NameBasedUuid
{
    /// <summary>名前空間 <paramref name="ns"/> と名前 <paramref name="name"/>（UTF-8）から版5の UUID を作る。</summary>
    public static Guid Version5(Guid ns, string name)
    {
        var nsBytes = ns.ToByteArray(bigEndian: true);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        // RFC 9562 の版5の定義によるハッシュ（ID を決まった値にするためで、衝突への強さにも秘密にも頼らない）。
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(nsBytes);
        hash.AppendData(nameBytes);
        var bytes = hash.GetHashAndReset()[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
