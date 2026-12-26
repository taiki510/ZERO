using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

// 文書（docs/specs/documents.md 4節、#550）が使う、予診の測定値と測定の項目の公開の読み。規則は書き写さず、O欄への引用（#535）と同じ読み
// （PreinterviewStore.ListQuotableAsync・GetMeasurementStatesAsync）を通す。権限の確かめと閲覧の記録は呼ぶ側（Documents）が行う。

/// <summary>予診の測定値の参照（<c>records.preinterview_measurement</c> の行の ID。版ごとに変わる）。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<PreinterviewMeasurementRef>))]
public readonly record struct PreinterviewMeasurementRef : IGuidIdentifier<PreinterviewMeasurementRef>
{
    public PreinterviewMeasurementRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(PreinterviewMeasurementRef));

    public Guid Value { get; }

    public static PreinterviewMeasurementRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out PreinterviewMeasurementRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 引用できる予診の測定値（documents.md 4節）。値は項目の桁にそろえた文字。<paramref name="StandardKind"/> は標準の種類（独自の項目は null）。
/// <paramref name="MeasuredOn"/> は測った日時の日本の日付。
/// </summary>
public sealed record QuotablePreinterviewValue(
    PreinterviewMeasurementRef MeasurementId, PreinterviewVersionId VersionId, MeasurementItemId ItemId, string ItemName, StandardMeasurementKind? StandardKind,
    MeasurementUnit Unit, string Value, DateTimeOffset MeasuredAt, DateOnly MeasuredOn, StaffId RecordedBy, EncounterId EncounterId)
{
    /// <summary>ログに値を出さない（ID だけ）。</summary>
    public override string ToString() => MeasurementId.ToString();
}

/// <summary>候補の1ページ（測った日時の新しい順）。<paramref name="Truncated"/> は上限で切ったか（「ない」と読ませない）。</summary>
public sealed record QuotablePreinterviewValuePage(IReadOnlyList<QuotablePreinterviewValue> Values, bool Truncated);

/// <summary>引用した予診の値の今の状態。</summary>
public enum QuotedPreinterviewStatus
{
    /// <summary>今の値。</summary>
    Current,

    /// <summary>予診が訂正された（新しい版がある）。</summary>
    Superseded,

    /// <summary>予診が取消された。</summary>
    Withdrawn,
}

/// <summary>引用した測定値の、その患者の値としての今の状態と、値そのもの。<paramref name="CurrentMeasurementId"/> は、訂正の後の版の同じ項目の値（なければ null）。</summary>
public sealed record QuotedPreinterviewValueState(QuotedPreinterviewStatus Status, PreinterviewMeasurementRef? CurrentMeasurementId, QuotablePreinterviewValue Value);

/// <summary>
/// 引用できる予診の測定値と、引用した値の今の状態を読む口（documents.md 4節、ADR-0063）。作業の単位のトランザクションの中で呼ぶ。読める範囲は要求の医療機関だけ。
/// </summary>
public interface IQuotablePreinterviewValues
{
    /// <summary>その患者の今の値（測った日時の新しい順）。期間は測った日の日本の日付（<paramref name="measuredBefore"/> の日は含まない）。</summary>
    Task<QuotablePreinterviewValuePage> ListCurrentAsync(PatientId patient, DateOnly? measuredBefore, int limit, CancellationToken cancellationToken);

    /// <summary>引用した値の状態。その患者の測定値でない ID（見つからない・別の患者・別の医療機関）は結果に入らない（どれかを分けない）。</summary>
    Task<IReadOnlyDictionary<PreinterviewMeasurementRef, QuotedPreinterviewValueState>> GetStatesAsync(
        PatientId patient, IReadOnlyCollection<PreinterviewMeasurementRef> ids, CancellationToken cancellationToken);
}

/// <summary>測定の項目1つ（患者の情報を持たない）。</summary>
public sealed record MeasurementItemFacts(MeasurementItemId ItemId, string Name, StandardMeasurementKind? StandardKind, MeasurementUnit Unit, int DecimalPlaces, bool Active);

/// <summary>測定の項目を読む口（documents.md 4節。様式の欄の対応を照らすため）。患者の情報を返さない。</summary>
public interface IMeasurementItemCatalog
{
    /// <summary>いまの医療機関の測定の項目（使わないものを含む。表示の順）。</summary>
    Task<IReadOnlyList<MeasurementItemFacts>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 項目ごとの、これまでに持った名前（今の名前を含む）。書き出しの取り込みが、差し込みの写しの名前を照らすために読む
    /// （#1244 の前は管理者が名前を変えられたので、今の名前とだけは照らせない。documents.md 11節の X2）。
    /// </summary>
    Task<IReadOnlyDictionary<MeasurementItemId, IReadOnlySet<string>>> GetNamesEverUsedAsync(CancellationToken cancellationToken);
}

internal sealed class QuotablePreinterviewValues(PreinterviewStore store) : IQuotablePreinterviewValues
{
    public async Task<QuotablePreinterviewValuePage> ListCurrentAsync(PatientId patient, DateOnly? measuredBefore, int limit, CancellationToken cancellationToken)
    {
        var all = (await store.ListQuotableAsync(patient, cancellationToken)).Select(ToPublic)
            .Where(v => measuredBefore is null || v.MeasuredOn < measuredBefore)
            .OrderByDescending(v => v.MeasuredAt).ThenBy(v => v.VersionId.Value).ThenBy(v => v.MeasurementId.Value).ToList();
        return new QuotablePreinterviewValuePage(all.Take(limit).ToList(), all.Count > limit);
    }

    public async Task<IReadOnlyDictionary<PreinterviewMeasurementRef, QuotedPreinterviewValueState>> GetStatesAsync(
        PatientId patient, IReadOnlyCollection<PreinterviewMeasurementRef> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return new Dictionary<PreinterviewMeasurementRef, QuotedPreinterviewValueState>();
        }

        var states = await store.GetMeasurementStatesAsync(patient, ids.Select(i => i.Value).ToList(), cancellationToken);
        return states.ToDictionary(s => new PreinterviewMeasurementRef(s.Key), s => new QuotedPreinterviewValueState(
            s.Value.State switch
            {
                QuotationCodes.Current => QuotedPreinterviewStatus.Current,
                QuotationCodes.Superseded => QuotedPreinterviewStatus.Superseded,
                QuotationCodes.Withdrawn => QuotedPreinterviewStatus.Withdrawn,
                _ => throw new InvalidOperationException("知らない測定値の状態です。"),
            },
            s.Value.CurrentMeasurementId is { } current ? new PreinterviewMeasurementRef(current) : null, ToPublic(s.Value.Measurement)));
    }

    private static QuotablePreinterviewValue ToPublic(QuotableMeasurement m) => new(
        new PreinterviewMeasurementRef(m.MeasurementId), m.VersionId, m.ItemId, m.ItemName, MeasurementItemCatalog.KindOf(m.StandardKind), m.Unit, m.Value, m.MeasuredAt,
        RecordStore.ServiceDateOf(m.MeasuredAt), m.RecordedBy, m.EncounterId);
}

internal sealed class MeasurementItemCatalog(RecordsDbContext db, IUnitOfWork unitOfWork) : IMeasurementItemCatalog
{
    internal static StandardMeasurementKind? KindOf(string? code) =>
        code is null ? null : MeasurementCodes.TryParseKind(code, out var kind) ? kind : throw new InvalidOperationException("測定の標準の種類の符号が一覧にありません。");

    public async Task<IReadOnlyList<MeasurementItemFacts>> ListAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await db.MeasurementItems.AsNoTracking().OrderBy(i => i.DisplayOrder).ThenBy(i => i.Code).ToListAsync(cancellationToken);
        return rows.Select(i => new MeasurementItemFacts(i.Id, i.Name, KindOf(i.StandardKind), MeasurementCodes.ParseUnit(i.Unit), i.DecimalPlaces, i.Active)).ToList();
    }

    public async Task<IReadOnlyDictionary<MeasurementItemId, IReadOnlySet<string>>> GetNamesEverUsedAsync(CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var names = await db.MeasurementItems.AsNoTracking().Select(i => new { ItemId = i.Id, i.Name }).ToListAsync(cancellationToken);
        names.AddRange(await db.MeasurementItemChanges.AsNoTracking().Select(c => new { c.ItemId, c.Name }).ToListAsync(cancellationToken));
        return names.GroupBy(n => n.ItemId).ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(n => n.Name).ToHashSet(StringComparer.Ordinal));
    }
}
