using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients;

// 外から届いた記録（検査会社の結果。docs/specs/lab-results-import.md 6.2・6.3、#533）を、ZERO の患者と照らすための読みの口。
// 読み取りだけで、操作の権限も閲覧の記録も確かめない（呼ぶ側の Orders が受け持つ。照合の材料を読むだけで、患者情報を画面に出すときは呼ぶ側が IPatientAccessAudit を通す）。

/// <summary>患者の基本情報の版の行の ID（patients.demographics_version の行。ADR-0022 の「版の行の ID で受け、その行がその患者のものか」）。版の番号ではない。</summary>
public readonly record struct DemographicsVersionId : IGuidIdentifier<DemographicsVersionId>
{
    public DemographicsVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(DemographicsVersionId));

    public Guid Value { get; }

    public static DemographicsVersionId From(Guid value) => new(value);

    public static bool TryParse(string? text, out DemographicsVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>照合に使う、患者の今の版の識別情報。<see cref="ToString"/> は値を伏せる（患者情報をログ・例外の文に出さない）。</summary>
public sealed record PatientMatchIdentity(
    PatientId PatientId,
    PatientNumber PatientNumber,
    string Name,
    string NameKana,
    DateOnly BirthDate,
    Sex Sex,
    int Version,
    DemographicsVersionId VersionId)
{
    /// <summary>カナの読みの鍵（<see cref="PatientReading"/> と同じ規則）。作れなければ null。</summary>
    public PatientReadingKey? Reading => PatientReading.TryCreateKey(NameKana, out var key) ? key : null;

    public override string ToString() => $"PatientMatchIdentity({PatientId})";
}

/// <summary>
/// 照合のための患者の読みの口（検査結果の取り込みと手の結び付け。lab-results-import.md 6.2・6.3）。作業の単位のトランザクションの中で呼ぶ。
/// いまの医療機関にいない患者は結果に入らない（行単位のセキュリティ。別の医療機関の患者番号は「いない」と同じ）。
/// </summary>
public interface IPatientIdentityMatching
{
    /// <summary>患者番号ごとの今の版の識別情報。見つからない番号と、同じ番号の患者が2人以上読める番号（一意の守りが破れたとき）は辞書に入らない。</summary>
    Task<IReadOnlyDictionary<PatientNumber, PatientMatchIdentity>> FindByNumbersAsync(IReadOnlyCollection<PatientNumber> numbers, CancellationToken cancellationToken);

    /// <summary>患者IDごとの今の版の識別情報。見えない患者は辞書に入らない。</summary>
    Task<IReadOnlyDictionary<PatientId, PatientMatchIdentity>> GetCurrentAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken);

    /// <summary>
    /// （患者、基本情報の版の番号）ごとの識別情報（lab-results-review.md 4節。結び付けた時点の版と今の版の食い違いを示すため）。
    /// 見えない患者と、ない版は辞書に入らない。
    /// </summary>
    Task<IReadOnlyDictionary<(PatientId Patient, int Version), PatientMatchIdentity>> GetByVersionsAsync(
        IReadOnlyCollection<(PatientId Patient, int Version)> references, CancellationToken cancellationToken);
}

internal sealed class PatientIdentityMatching(PatientQueries queries, IUnitOfWork unitOfWork) : IPatientIdentityMatching
{
    public async Task<IReadOnlyDictionary<PatientNumber, PatientMatchIdentity>> FindByNumbersAsync(IReadOnlyCollection<PatientNumber> numbers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        var values = numbers.Select(n => n.Value).Distinct().ToList();
        var result = new Dictionary<PatientNumber, PatientMatchIdentity>();
        if (values.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await ReadAsync(queries.Db.Patients.AsNoTracking().Where(p => values.Contains(p.PatientNumber)), cancellationToken);
        foreach (var group in rows.GroupBy(r => r.PatientNumber))
        {
            var list = group.ToList();
            if (list.Count == 1)
            {
                result[group.Key] = list[0];
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<PatientId, PatientMatchIdentity>> GetCurrentAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var list = ids.Distinct().ToList();
        if (list.Count == 0)
        {
            return new Dictionary<PatientId, PatientMatchIdentity>();
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await ReadAsync(queries.Db.Patients.AsNoTracking().Where(p => list.Contains(p.Id)), cancellationToken);
        return rows.ToDictionary(r => r.PatientId);
    }

    public async Task<IReadOnlyDictionary<(PatientId Patient, int Version), PatientMatchIdentity>> GetByVersionsAsync(
        IReadOnlyCollection<(PatientId Patient, int Version)> references, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(references);
        var result = new Dictionary<(PatientId Patient, int Version), PatientMatchIdentity>();
        var wanted = references.ToHashSet();
        if (wanted.Count == 0)
        {
            return result;
        }

        var ids = wanted.Select(r => r.Patient).Distinct().ToList();
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from p in queries.Db.Patients.AsNoTracking()
                          join v in queries.Db.Versions.AsNoTracking() on p.Id equals v.PatientId
                          where ids.Contains(p.Id)
                          select new { p.Id, p.PatientNumber, v.Name, v.NameKana, v.BirthDate, v.Sex, v.Version, VersionId = v.Id }).ToListAsync(cancellationToken);
        foreach (var r in rows)
        {
            var key = (r.Id, r.Version);
            if (wanted.Contains(key))
            {
                result[key] = new PatientMatchIdentity(r.Id, new PatientNumber(r.PatientNumber), r.Name, r.NameKana, r.BirthDate, SexCodes.Parse(r.Sex), r.Version,
                    DemographicsVersionId.From(r.VersionId));
            }
        }

        return result;
    }

    private async Task<List<PatientMatchIdentity>> ReadAsync(IQueryable<PatientRow> patients, CancellationToken ct)
    {
        var rows = await (from p in patients
                          join v in queries.Current on p.Id equals v.PatientId
                          select new { p.Id, p.PatientNumber, v.Name, v.NameKana, v.BirthDate, v.Sex, v.Version, VersionId = v.Id }).ToListAsync(ct);
        return rows.Select(r => new PatientMatchIdentity(r.Id, new PatientNumber(r.PatientNumber), r.Name, r.NameKana, r.BirthDate, SexCodes.Parse(r.Sex), r.Version,
            DemographicsVersionId.From(r.VersionId))).ToList();
    }
}
