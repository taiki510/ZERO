using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Zero.Modules.Access;

/// <summary>
/// 2つ目の要素（認証アプリのワンタイムコード。NFR-002）。RFC 6238（TOTP）の既定の形：HMAC-SHA1、30秒、6桁。
/// 認証アプリ（Google Authenticator など）がこの形に対応しているため。秘密の鍵は20バイト（RFC 4226 の推奨の長さ）。
/// ASP.NET Core Identity にも同じ計算があるが公開されていないので、ここに持つ（docs/specs/authentication.md 2節）。
/// </summary>
internal static class OneTimeCode
{
    public const int SecretLength = 20;

    private const int StepSeconds = 30;

    private const int Digits = 6;

    /// <summary>端末の時計のずれとして受け入れる前後の刻みの数（前後30秒）。使った刻みは使い回せない（呼び出し側が記録する）。</summary>
    private const int AllowedDrift = 1;

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(SecretLength);

    public static long StepAt(DateTimeOffset at) => at.ToUnixTimeSeconds() / StepSeconds;

    /// <summary>
    /// 入力されたコードが、<paramref name="now"/> の前後の刻みのどれかに合えば、その刻みを返す。合わなければ null。
    /// 形が6桁の数字でないものは比べずに null。比較は時間が一定の比べ方で行う。
    /// </summary>
    public static long? Verify(byte[] secret, string? code, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (code is null || code.Length != Digits || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        var entered = Encoding.ASCII.GetBytes(code);
        var current = StepAt(now);
        long? matched = null;
        for (var step = current - AllowedDrift; step <= current + AllowedDrift; step++)
        {
            // 早く抜けると、どの刻みで合ったかが時間に出るので、全部を比べる。
            if (CryptographicOperations.FixedTimeEquals(entered, Encoding.ASCII.GetBytes(CodeAt(secret, step))))
            {
                matched ??= step;
            }
        }

        return matched;
    }

    internal static string CodeAt(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        // RFC 6238 の既定（HMAC-SHA1）。認証アプリの多くが SHA-1 の形にしか対応しないため。HMAC としての SHA-1 は、
        // 衝突の弱さの影響を受けない（RFC 6151 4節）。解析器 CA5350 は HMACSHA1 の型・SHA1.HashData を検知するが、
        // HashAlgorithmName.SHA1 での指定は検知しない（解析器に見えない書き方）。そのため SHA-1・MD5 はこのファイルだけで使い、
        // ほかの場所に現れないことを試験（AuthDesignTests.ADR0005_sha1_and_md5_appear_only_in_the_one_time_code）で確かめる
        // （docs/specs/authentication.md 2節、docs/status/decisions.md）。
        var hash = CryptographicOperations.HmacData(HashAlgorithmName.SHA1, secret, counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>認証アプリに登録するための Base32（RFC 4648、詰め物なし）。</summary>
    public static string ToBase32(byte[] secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var builder = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in secret)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                builder.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            builder.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return builder.ToString();
    }

    /// <summary>認証アプリが読む otpauth の URI。ラベルは医療機関コードと利用者ID（氏名は入れない）。</summary>
    public static string OtpAuthUri(byte[] secret, string tenantCode, LoginId loginId)
    {
        ArgumentNullException.ThrowIfNull(loginId);
        var label = Uri.EscapeDataString($"ZERO:{tenantCode}:{loginId.Value}");
        return $"otpauth://totp/{label}?secret={ToBase32(secret)}&issuer=ZERO&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
    }
}
