using Microsoft.AspNetCore.Identity;

namespace Zero.Modules.Access;

/// <summary>
/// パスワードの条件（NFR-003）と保存（NFR-004）。
/// <list type="bullet">
/// <item>8文字以上（二要素認証と組み合わせるので。NFR-003 の1）、128文字以下、英字と数字を両方含む。</item>
/// <item>利用者ID・氏名を含まない、よく使われるパスワードの一覧にない（NFR-003 の3）。大文字と小文字は区別せずに比べる。</item>
/// <item>有効期限は持たない（NFR-003 の4）。</item>
/// <item>保存は ASP.NET Core Identity の <see cref="PasswordHasher{TUser}"/>（PBKDF2、利用者ごとの塩。NFR-004 の1、ADR-0005）。</item>
/// </list>
/// 理由の文言には入力したパスワードを入れない。
/// </summary>
internal static class PasswordPolicy
{
    public const int MinimumLength = 8;

    public const int MaximumLength = 128;

    private static readonly PasswordHasher<object> Hasher = new();

    /// <summary>
    /// 利用者がいないときにも同じ手間の照合をするための値（応答の時間から利用者の有無を探られにくくする）。
    /// 起動ごとに乱数から作る。
    /// </summary>
    private static readonly string DummyHash = Hasher.HashPassword(new object(), Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)));

    /// <summary>条件に合わない理由（なければ null）。</summary>
    public static string? Validate(string? password, LoginId loginId, string displayName)
    {
        ArgumentNullException.ThrowIfNull(loginId);
        if (string.IsNullOrEmpty(password) || password.Length < MinimumLength)
        {
            return $"パスワードは{MinimumLength}文字以上にしてください。";
        }

        if (password.Length > MaximumLength)
        {
            return $"パスワードは{MaximumLength}文字以下にしてください。";
        }

        if (!password.Any(char.IsLetter) || !password.Any(char.IsAsciiDigit))
        {
            return "パスワードには英字と数字を両方含めてください。";
        }

        var lowered = password.ToLowerInvariant();
        if (lowered.Contains(loginId.Value, StringComparison.Ordinal))
        {
            return "パスワードに利用者IDを含めないでください。";
        }

        if (NameParts(displayName).Any(part => lowered.Contains(part, StringComparison.Ordinal)))
        {
            return "パスワードに氏名を含めないでください。";
        }

        if (CommonPasswords.Contains(lowered))
        {
            return "よく使われるパスワードは使えません。";
        }

        return null;
    }

    public static string Hash(string password) => Hasher.HashPassword(new object(), password);

    /// <summary>照合する。保存値が古い形式なら <paramref name="rehash"/> が true（新しい形式で保存し直す）。</summary>
    public static bool Verify(string storedHash, string? password, out bool rehash)
    {
        rehash = false;
        if (string.IsNullOrEmpty(password) || password.Length > MaximumLength)
        {
            Hasher.VerifyHashedPassword(new object(), DummyHash, "x");
            return false;
        }

        var result = Hasher.VerifyHashedPassword(new object(), storedHash, password);
        rehash = result == PasswordVerificationResult.SuccessRehashNeeded;
        return result is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
    }

    /// <summary>利用者がいないときの照合（結果は常に false）。</summary>
    public static void VerifyAgainstDummy(string? password) =>
        Hasher.VerifyHashedPassword(new object(), DummyHash, string.IsNullOrEmpty(password) || password.Length > MaximumLength ? "x" : password);

    /// <summary>氏名を、空白を除いた全体と、2文字以上の各部分に分ける（「試験 太郎」→「試験太郎」「試験」「太郎」）。</summary>
    private static IEnumerable<string> NameParts(string displayName)
    {
        var parts = displayName.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var joined = string.Concat(parts);
        if (joined.Length >= 2)
        {
            yield return joined;
        }

        foreach (var part in parts.Where(p => p.Length >= 2))
        {
            yield return part;
        }
    }

    /// <summary>
    /// よく使われるパスワードの一覧（小文字にしたもの。8文字以上で英数字を含むものだけを載せる。それ以外は上の条件で拒まれる）。
    /// 公開されている流出パスワードの上位の一覧から、この条件に当たるものを選んだ【推測を含む】。
    /// 一覧は完全ではない。足すときは小文字で足す。
    /// </summary>
    private static readonly HashSet<string> CommonPasswords = new(StringComparer.Ordinal)
    {
        "password1", "password12", "password123", "password1234", "passw0rd", "p@ssw0rd", "p@ssword1", "pa55word",
        "qwerty123", "qwerty12", "qwerty1234", "qwertyuiop1", "1qaz2wsx", "1q2w3e4r", "1q2w3e4r5t", "zaq12wsx", "q1w2e3r4",
        "q1w2e3r4t5", "12345678a", "123456789a", "1234567890a", "a12345678", "a123456789", "abc12345", "abcd1234",
        "abc123456", "abcdef123", "123abc123", "1234abcd", "12qwaszx", "iloveyou1", "iloveyou2", "welcome1", "welcome123",
        "letmein1", "letmein123", "admin123", "admin1234", "administrator1", "changeme1", "changeme123", "trustno1",
        "sunshine1", "princess1", "football1", "baseball1", "monkey123", "dragon123", "master123", "superman1",
        "michael1", "jennifer1", "charlie1", "shadow123", "hello123", "freedom1", "whatever1", "computer1", "internet1",
        "starwars1", "pokemon123", "naruto123", "test1234", "test12345", "testtest1", "user1234", "guest1234", "login123",
        "secret123", "summer2024", "summer2025", "summer2026", "winter2024", "winter2025", "winter2026", "spring2026",
        "autumn2026", "tokyo2020", "japan1234", "nihon1234", "sakura123", "hokkaido1", "osaka1234", "kyoto1234",
        "doraemon1", "pikachu1", "1234qwer", "qwer1234", "asdf1234", "asdfgh123", "zxcvbnm1", "zxcv1234", "1qazxsw2",
        "aa123456", "aaa11111", "a1b2c3d4", "a1b2c3d4e5", "1a2b3c4d", "password2026", "clinic123", "hospital1",
        "doctor123", "nurse1234", "medical1", "karte1234", "kanja1234", "byouin123", "iryou1234",
    };
}
