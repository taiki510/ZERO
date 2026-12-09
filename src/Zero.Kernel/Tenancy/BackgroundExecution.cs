namespace Zero.Kernel.Tenancy;

/// <summary>
/// いまの DI の範囲が、職員の要求ではなくアプリの背景の処理（ADR-0038）のものであることの印。背景の処理が範囲を作った直後に1回だけ
/// <see cref="Enter"/> を呼ぶ。要求の範囲では呼ばない（既定は「背景の処理でない」）。
/// 職員のいない書き込み（例：受付の遷移の主体 system。ADR-0038 決定4）を受ける口が、「今の範囲に職員がいない」だけでなく
/// 「背景の処理の範囲にいる」ことを積極的に確かめるために使う（ログイン済みで職員に結び付かない利用者の要求を、背景の処理と取り違えない）。
/// </summary>
public sealed class BackgroundExecution
{
    /// <summary>背景の処理の範囲か。</summary>
    public bool IsActive { get; private set; }

    /// <summary>この範囲を背景の処理の範囲にする（戻す口は置かない）。</summary>
    public void Enter() => IsActive = true;
}
