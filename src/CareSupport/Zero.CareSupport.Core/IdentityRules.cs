namespace Zero.CareSupport.Core;

/// <summary>
/// 台帳の登録の本人の照らし（docs/specs/care-followup.md 6.7節、tenant-export.md 17.2 の (3)、HZ-313）。
/// 鍵（患者番号）が後から別の人を指すようになったこと（取り込み先の連携元の構成の誤り、連携元での番号の付け直し・使い回し）に、
/// 鍵だけでは気づけない。そこで、登録のときに職員が確かめた生年月日（care.enrollment.identity_birth_date）を、連携元を読むたびに比べる。
/// 抽出・作業の一覧・作業の詳細・「予約ありで閉じる」の予定の照らしは、どれもこの1か所で判定する。
/// </summary>
public static class IdentityRules
{
    /// <summary>
    /// 連携元で患者をちょうど1人読めたときの状態（Readable・Inactive・Deceased）に、本人の照らしを重ねる。
    /// 登録に値がなければ <see cref="SourceState.IdentityUnconfirmed"/>、連携元の生年月日が違う（連携元に生年月日がないときを含む）なら
    /// <see cref="SourceState.IdentityMismatch"/>、合えば元の状態のまま。
    /// 使われていない・死亡より先に本人の照らしを出す：別の人の「死亡」を見て、職員が登録を理由 deceased で終えないようにするため。
    /// </summary>
    /// <param name="sourceState">連携元の引きの状態（患者が1人いるときの状態）。</param>
    /// <param name="identityBirthDate">登録のときに確かめた生年月日（NULL は移行より前の登録）。</param>
    /// <param name="sourceBirthDate">連携元の患者の生年月日。</param>
    public static SourceState Check(SourceState sourceState, DateOnly? identityBirthDate, DateOnly? sourceBirthDate)
    {
        if (identityBirthDate is not { } confirmed)
        {
            return SourceState.IdentityUnconfirmed;
        }

        return sourceBirthDate == confirmed ? sourceState : SourceState.IdentityMismatch;
    }

    /// <summary>本人を確かめられない状態か（この登録の連携元の患者の情報を、表示にも判定にも使わない）。</summary>
    public static bool IsIdentityFailure(SourceState state) => state is SourceState.IdentityMismatch or SourceState.IdentityUnconfirmed;
}
