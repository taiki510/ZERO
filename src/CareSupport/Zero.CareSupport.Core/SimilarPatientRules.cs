namespace Zero.CareSupport.Core;

/// <summary>
/// 台帳の登録の前の、同じ読み・同じ生年月日の患者の数（docs/specs/care-enrollment.md 4節、HZ-215）。
/// 1つの数の意味：0 = 確かめて、いない。1以上 = いる。null = 確かめられなかった（「いない」と読まない）。
/// </summary>
public static class SimilarPatientRules
{
    /// <summary>
    /// 連携元が数えた数（いま確かめている本人を含む）から、本人を除いた数。
    /// 0 は、本人すら一致していない（数え方が合っていない）ので「数えられなかった」（null）にする。0（いない）にすると、似た患者を見落とさせる。
    /// </summary>
    public static int? ExcludingSelf(int? counted) => counted is { } n && n > 0 ? n - 1 : null;

    /// <summary>登録の前に「この患者で合っている」と職員が確かめる必要があるか：どれかの数が1以上か、数えられなかった。</summary>
    public static bool NeedsAcknowledgement(int? sameKana, int? sameBirthDate, int? sameKanaAndBirthDate) =>
        sameKana is not 0 || sameBirthDate is not 0 || sameKanaAndBirthDate is not 0;
}
