using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>記録ID（records.clinical_record の行。docs/specs/visit-flow.md 4.2節）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<RecordId>))]
public readonly record struct RecordId : IGuidIdentifier<RecordId>
{
    public RecordId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(RecordId));

    public Guid Value { get; }

    public static RecordId From(Guid value) => new(value);

    public static RecordId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out RecordId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>確定した版のID（records.record_version の行。ADR-0024）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<RecordVersionId>))]
public readonly record struct RecordVersionId : IGuidIdentifier<RecordVersionId>
{
    public RecordVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(RecordVersionId));

    public Guid Value { get; }

    public static RecordVersionId From(Guid value) => new(value);

    public static RecordVersionId New() => new(Guid.NewGuid());

    public static bool TryParse(string? text, out RecordVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 受付の記録の事実（visit-flow.md 4.2節。会計連携が「確定した記録があるか」「送った後に変わったか」の判断に使う）。
/// 記録の中身・書き手は持たない。
/// </summary>
/// <param name="FinalizedPhysicianRecordCount">確定した版があり、取消していない医師の記録の件数（取消を数えない。#422、record-corrections.md 4.2）。</param>
/// <param name="LastFinalizedAt">版1の確定の最後の時刻（DB の時刻。取消した記録も数える）。確定した記録がなければ null。</param>
/// <param name="LastCorrectedAt">版2以降（訂正）の確定の最後の時刻。なければ null。</param>
/// <param name="LastVoidedAt">取消の最後の時刻。なければ null。</param>
public sealed record EncounterRecordFacts(
    int FinalizedPhysicianRecordCount, DateTimeOffset? LastFinalizedAt, DateTimeOffset? LastCorrectedAt = null, DateTimeOffset? LastVoidedAt = null)
{
    /// <summary>確定・訂正・取消の最後の時刻（会計連携が送信の時刻と比べて「送った後に変わった」を決める。BL-5）。どれもなければ null。下書きの保存・破棄は数えない。</summary>
    public DateTimeOffset? LastChangedAt => new[] { LastFinalizedAt, LastCorrectedAt, LastVoidedAt }.Max();
}

/// <summary>受付の記録の事実を読む公開の口（読み取りだけ。BillingLink が使う。#246）。作業の単位のトランザクションの中で呼ぶ。</summary>
public interface IEncounterRecordFacts
{
    Task<EncounterRecordFacts> GetAsync(EncounterId encounter, CancellationToken cancellationToken);
}

/// <summary>受付に残っている、確定も破棄もしていない指示の下書き（種類と作成者だけ。中身は持たない）。</summary>
/// <param name="Kind">指示の種類（今は "prescription" だけ。検査の指示を足すときに増やす）。</param>
/// <param name="Author">下書きの作成者。</param>
public sealed record OpenOrderDraft(string Kind, StaffId Author);

/// <summary>
/// 受付の、確定も破棄もしていない指示の下書きを数える口（docs/specs/prescriptions.md 4.2・6.5節、ADR-0036 の決定3）。Records が定め、Orders が実装する
/// （Records は Orders を参照できないため）。医師の記録の確定は、1件でもあれば 409 open-prescription-drafts で止まる（処方が下書きのまま受付が「診察終了」にならない）。
/// 登録がなければ起動を止める（なければ「下書きなし」と読んで記録を確定させてしまうため）。受付の行のロックの下、作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IEncounterOpenOrderDrafts
{
    Task<IReadOnlyList<OpenOrderDraft>> ListAsync(EncounterId encounter, CancellationToken cancellationToken);
}
