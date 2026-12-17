using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

// 病名の公開の型（docs/specs/diseases.md 4.2・4.3）。病名は患者に属し、医師の確定で版ができる。ほかの病名の型は internal。

/// <summary>病名ID（orders.disease の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<DiseaseId>))]
public readonly record struct DiseaseId : IGuidIdentifier<DiseaseId>
{
    public DiseaseId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(DiseaseId));

    public Guid Value { get; }

    public static DiseaseId From(Guid value) => new(value);

    public static DiseaseId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out DiseaseId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>病名の確定した版のID（orders.disease_version の行）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<DiseaseVersionId>))]
public readonly record struct DiseaseVersionId : IGuidIdentifier<DiseaseVersionId>
{
    public DiseaseVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(DiseaseVersionId));

    public Guid Value { get; }

    public static DiseaseVersionId From(Guid value) => new(value);

    public static DiseaseVersionId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out DiseaseVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>ZERO の病名のマスタの符号（disease_master.code。書式は MasterCodeFormat。DrugCode と同じ形）。</summary>
public readonly record struct DiseaseCode
{
    private DiseaseCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out DiseaseCode code)
    {
        code = MasterCodeFormat.IsValid(text) ? new DiseaseCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>ZERO の修飾語のマスタの符号（disease_modifier_master.code）。</summary>
public readonly record struct DiseaseModifierCode
{
    private DiseaseModifierCode(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out DiseaseModifierCode code)
    {
        code = MasterCodeFormat.IsValid(text) ? new DiseaseModifierCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>
/// 傷病名コード（レセプト電算処理の7桁。^[0-9]{7}\z）。未コード化の病名は <see cref="Uncoded"/>（diseases.md 4.2）。
/// 患者の情報ではないので ToString は値をそのまま出す（DrugClaimCode と同じ）。
/// </summary>
public readonly partial record struct DiseaseClaimCode
{
    private DiseaseClaimCode(string value) => Value = value;

    public string Value { get; }

    /// <summary>
    /// 未コード化傷病名の符号（0000999）。この1か所にだけ置く。公開資料で知られている値だが一次資料で確かめていない【要確認】（diseases.md 4.2・12節の未決6）。
    /// DB には写さない（disease_content.disease_code が NULL なら未コード化）。マスタの claim_code はこの値を持てない（CHECK）。
    /// </summary>
    public static DiseaseClaimCode Uncoded { get; } = new("0000999");

    [GeneratedRegex(@"^[0-9]{7}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool TryParse([NotNullWhen(true)] string? text, out DiseaseClaimCode code)
    {
        code = text is not null && Pattern().IsMatch(text) ? new DiseaseClaimCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>修飾語コード（4桁。^[0-9]{4}\z）。</summary>
public readonly partial record struct DiseaseModifierClaimCode
{
    private DiseaseModifierClaimCode(string value) => Value = value;

    public string Value { get; }

    [GeneratedRegex(@"^[0-9]{4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool TryParse([NotNullWhen(true)] string? text, out DiseaseModifierClaimCode code)
    {
        code = text is not null && Pattern().IsMatch(text) ? new DiseaseModifierClaimCode(text) : default;
        return code.Value is not null;
    }

    public override string ToString() => Value;
}

/// <summary>転帰（DB 'none'・'cured'・'died'・'discontinued'・'transferred'）。</summary>
public enum DiseaseOutcome
{
    None,
    Cured,
    Died,
    Discontinued,
    Transferred,
}

/// <summary>版の変わり方（DB 'added'・'outcome'・'updated'・'corrected'。diseases.md 4.1）。</summary>
public enum DiseaseChangeKind
{
    Added,
    Outcome,
    Updated,
    Corrected,
}

/// <summary>修飾語の位置（接頭語・接尾語。表示の並べ方に使う）。</summary>
public enum ModifierPosition
{
    Prefix,
    Suffix,
}

/// <summary>
/// 転帰と転帰日の組。生成の関数 <see cref="TryCreate"/> で「None ⇔ 転帰日が null」を守る（引数つきの公開のコンストラクタを持たない）。既定値は転帰なし。
/// 転帰日が開始日より前でないことは、開始日と合わせて <see cref="DiseaseState"/> の生成で確かめる。
/// </summary>
public readonly record struct DiseaseOutcomeOn
{
    private DiseaseOutcomeOn(DiseaseOutcome outcome, DateOnly? on)
    {
        Outcome = outcome;
        On = on;
    }

    public DiseaseOutcome Outcome { get; }

    public DateOnly? On { get; }

    /// <summary>転帰なし。</summary>
    public static DiseaseOutcomeOn None => default;

    public static bool TryCreate(DiseaseOutcome outcome, DateOnly? on, out DiseaseOutcomeOn result)
    {
        var ok = Enum.IsDefined(outcome) && (outcome == DiseaseOutcome.None) == (on is null);
        result = ok ? new DiseaseOutcomeOn(outcome, on) : default;
        return ok;
    }
}

/// <summary>病名の名前（コード化した病名か、マスタにない病名）。この2つ以外の派生を作らせない。</summary>
public abstract record DiseaseName
{
    private protected DiseaseName()
    {
    }

    /// <summary>傷病名コード。未コード化は <see cref="DiseaseClaimCode.Uncoded"/>。</summary>
    public DiseaseClaimCode ClaimCodeOrUncoded => this switch
    {
        CodedDiseaseName coded => coded.ClaimCode,
        _ => DiseaseClaimCode.Uncoded,
    };
}

/// <summary>マスタから選んだ病名。値は版が指すマスタの行の値（今の版で引き直さない）。Name は表示・送る明細の写しのためで、ログに出さない。</summary>
public sealed record CodedDiseaseName(MasterReleaseId Release, DiseaseCode Code, string Name, DiseaseClaimCode ClaimCode) : DiseaseName;

/// <summary>マスタにない病名（医師の自由記述）。傷病名コードは常に未コード化の符号（<see cref="DiseaseName.ClaimCodeOrUncoded"/>）。</summary>
public sealed record UncodedDiseaseName(string Name) : DiseaseName;

/// <summary>修飾語（版が指すマスタの行の値）。</summary>
public sealed record DiseaseModifier(MasterReleaseId Release, DiseaseModifierCode Code, string Name, DiseaseModifierClaimCode ClaimCode, ModifierPosition Position);

/// <summary>
/// 病名の状態の全体（diseases.md 4.2）。生成の関数 <see cref="TryCreate"/> で「転帰日 ≧ 開始日」と修飾語の数（0〜20）・重複なしを確かめる。
/// 修飾語の並びの番号は配列の順に1から振るので、連続は型で保たれる。
/// </summary>
public sealed record DiseaseState
{
    /// <summary>修飾語の上限（DB の CHECK と同じ。【要確認】diseases.md 5.3）。</summary>
    public const int MaxModifiers = 20;

    private DiseaseState(DiseaseName name, IReadOnlyList<DiseaseModifier> modifiers, DateOnly startedOn, bool suspected, bool primary, DiseaseOutcomeOn outcome)
    {
        Name = name;
        Modifiers = modifiers;
        StartedOn = startedOn;
        Suspected = suspected;
        Primary = primary;
        Outcome = outcome;
    }

    public DiseaseName Name { get; }

    public IReadOnlyList<DiseaseModifier> Modifiers { get; }

    public DateOnly StartedOn { get; }

    public bool Suspected { get; }

    public bool Primary { get; }

    public DiseaseOutcomeOn Outcome { get; }

    /// <summary>作れなければ false と理由の符号（outcome-before-start・too-many-modifiers・duplicate-modifier）。</summary>
    public static bool TryCreate(DiseaseName name, IReadOnlyList<DiseaseModifier> modifiers, DateOnly startedOn, bool suspected, bool primary, DiseaseOutcomeOn outcome,
        [NotNullWhen(true)] out DiseaseState? state, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(modifiers);
        state = null;
        if (outcome.On is DateOnly on && on < startedOn)
        {
            error = "outcome-before-start";
            return false;
        }

        if (modifiers.Count > MaxModifiers)
        {
            error = "too-many-modifiers";
            return false;
        }

        if (modifiers.Select(m => (m.Release, m.Code)).Distinct().Count() != modifiers.Count)
        {
            error = "duplicate-modifier";
            return false;
        }

        state = new DiseaseState(name, modifiers.ToArray(), startedOn, suspected, primary, outcome);
        error = null;
        return true;
    }
}

/// <summary>
/// 受付で確定した病名の版1件（BillingLink が BL-4b で使う。diseases.md 4.3）。項目はすべて型つき（素の string を持たない）。
/// </summary>
/// <param name="IsCurrent">この版が今の版か（読んだ時点の値。後の受付の操作で true から false に変わりうる。4.4）。</param>
public sealed record FinalizedDiseaseForBilling(
    DiseaseId DiseaseId,
    DiseaseVersionId VersionId,
    int VersionNumber,
    PatientId PatientId,
    DiseaseChangeKind ChangeKind,
    DiseaseName Name,
    IReadOnlyList<DiseaseModifier> Modifiers,
    DateOnly StartedOn,
    bool Suspected,
    bool Primary,
    DiseaseOutcomeOn Outcome,
    bool IsCurrent,
    DateTimeOffset FinalizedAt);

/// <summary>
/// 受付で確定した病名の版を読む公開の口（diseases.md 4.3）。作業の単位のトランザクションの中で呼ぶ。行単位のセキュリティで今の医療機関の行だけを読む。
/// 病名ごとに、その受付で確定した版のうち版の番号がいちばん大きいもの1つを、病名の版1の確定の時刻・病名の ID の順で返す。その受付で版のない病名は返さない。
/// 取消した病名の版は返さない（diseases.md 15.2・15.4、REQ-406 の9）。
/// </summary>
public interface IEncounterDiseasesForBilling
{
    Task<IReadOnlyList<FinalizedDiseaseForBilling>> ListAsync(EncounterId encounter, CancellationToken cancellationToken);

    /// <summary>
    /// その受付で確定した版のうち、病名に取消の行がある版のすべてと、それらの取消の時刻の最大（diseases.md 15.4）。会計連携の「送り直すものなし」の条件と、
    /// 送った後に取消した病名の数に使う（15.7）。中身は返さない。
    /// </summary>
    Task<EncounterDiseaseCancellations> CancellationsAsync(EncounterId encounter, CancellationToken cancellationToken);
}

/// <summary>受付で確定した版のうち、取消した病名の版の集まり（diseases.md 15.4）。</summary>
/// <param name="CancelledVersions">取消した病名の版の ID。</param>
/// <param name="LastCancelledAt">それらの取消の時刻の最大（示すためだけ）。なければ null。</param>
public sealed record EncounterDiseaseCancellations(IReadOnlySet<DiseaseVersionId> CancelledVersions, DateTimeOffset? LastCancelledAt);

/// <summary>
/// 病名の版を送った受付の事実（diseases.md 15.4。Orders が定め、BillingLink が実装する。ADR-0023 の決定4）。取消の前の読み・取消の応答で、
/// 「取消すと、送った後に変わった印が付く受付」を示すために使う。作業の単位のトランザクションの中で呼ぶ。中身は返さない。
/// </summary>
public interface IDiseaseSubmissionFacts
{
    /// <summary>
    /// 印を考える受付（取消の受付・来院がレセコンにない受付を除く）で、処方・病名の基準があり、印の比べに使う送った病名の版の集まりに、
    /// 渡した版のどれかを含む受付（受付の ID の集まり）。
    /// </summary>
    Task<IReadOnlyList<EncounterId>> ListSentEncountersAsync(IReadOnlyCollection<DiseaseVersionId> versions, CancellationToken cancellationToken);
}
