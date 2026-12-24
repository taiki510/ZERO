using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients;

/// <summary>
/// 標準 API（FHIR の Patient）に要る患者の識別情報（docs/specs/fhir-read-batch.md 4.2節）。今の版の氏名・カナ・生年月日・性別と、今の版の番号だけ。
/// 同じ読みの患者の印・同一人物の疑いの印・住所・電話番号は持たない（Patient の応答に出さないもの。fhir-read-api.md 6.1節）。
/// </summary>
public sealed record PatientStandardIdentity(
    PatientId PatientId,
    PatientNumber PatientNumber,
    string Name,
    string NameKana,
    DateOnly BirthDate,
    Sex Sex,
    int Version);

/// <summary>
/// 標準 API（FhirApi）のための患者の読みの口（docs/specs/fhir-read-batch.md 4.2節、#415）。読み取りだけ。
/// 操作の権限も患者ごとの閲覧の記録も確かめない（呼ぶ側の FhirApi が受け持つ。ADR-0033）。まとめて読めるので、
/// この型を参照してよい部品は FhirApi だけに構造の試験（T-S3）で限る。作業の単位のトランザクションの中で呼ぶ。
/// 結果は鍵（患者ID・患者番号）の辞書で返し、並びに頼らない。いまの医療機関にいない患者は辞書に入らない（行単位のセキュリティと医療機関の共通フィルタ。ADR-0015）。
/// </summary>
public interface IStandardApiPatientReads
{
    /// <summary>患者番号で患者を引く。いまの医療機関にいなければ null（別の医療機関の患者も null）。</summary>
    Task<PatientId?> FindByNumberAsync(PatientNumber number, CancellationToken cancellationToken);

    /// <summary>患者番号ごとの識別情報。見つからない番号と、同じ番号の患者が2人以上読める番号（一意の守りが破れたとき）は辞書に入らない。</summary>
    Task<IReadOnlyDictionary<PatientNumber, PatientStandardIdentity>> FindIdentitiesByNumbersAsync(IReadOnlyCollection<PatientNumber> numbers, CancellationToken cancellationToken);

    /// <summary>患者IDごとの識別情報。見えない患者は辞書に入らない。</summary>
    Task<IReadOnlyDictionary<PatientId, PatientStandardIdentity>> GetIdentitiesAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken);

    /// <summary>渡した患者IDのうち、いまの医療機関にいる患者。</summary>
    Task<IReadOnlySet<PatientId>> ExistingAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken);

    /// <summary>
    /// 読み・生年月日（両方なら両方）が今の版と同じ患者の数（docs/specs/care-enrollment.md 5節、ADR-0062）。返すのは整数だけで、誰かは返さない。
    /// 使われていない記録も数え、過去の版は数えない。どちらも渡さなければ例外（全員の数を返す口にしない）。
    /// </summary>
    Task<int> CountAsync(PatientReadingKey? reading, DateOnly? birthDate, CancellationToken cancellationToken);
}

internal sealed class StandardApiPatientReads(PatientQueries queries, IUnitOfWork unitOfWork) : IStandardApiPatientReads
{
    public async Task<PatientId?> FindByNumberAsync(PatientNumber number, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var value = number.Value;
        var ids = await queries.Db.Patients.AsNoTracking().Where(p => p.PatientNumber == value).Select(p => p.Id).ToListAsync(cancellationToken);
        return ids.Count == 1 ? ids[0] : null; // 医療機関の中で一意（一意の索引）。別の医療機関の患者は見えない
    }

    public async Task<IReadOnlyDictionary<PatientNumber, PatientStandardIdentity>> FindIdentitiesByNumbersAsync(
        IReadOnlyCollection<PatientNumber> numbers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        var values = numbers.Select(n => n.Value).Distinct().ToList();
        var result = new Dictionary<PatientNumber, PatientStandardIdentity>();
        if (values.Count == 0)
        {
            return result;
        }

        // 番号は医療機関の中で一意（一意の索引）。それでも同じ番号の行が2つ以上読めたとき（一意・分離の守りが破れたとき）は、
        // どちらか1人を本人として返さず、その番号を辞書に入れない（見つからないと同じ。FindByNumberAsync と同じ扱い。#436 の臨床安全の推奨2）。
        foreach (var group in (await ReadAsync(queries.Db.Patients.AsNoTracking().Where(p => values.Contains(p.PatientNumber)), cancellationToken)).GroupBy(i => i.PatientNumber))
        {
            var identities = group.ToList();
            if (identities.Count == 1)
            {
                result[group.Key] = identities[0];
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<PatientId, PatientStandardIdentity>> GetIdentitiesAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var list = ids.Distinct().ToList();
        var result = new Dictionary<PatientId, PatientStandardIdentity>();
        if (list.Count == 0)
        {
            return result;
        }

        foreach (var identity in await ReadAsync(queries.Db.Patients.AsNoTracking().Where(p => list.Contains(p.Id)), cancellationToken))
        {
            result[identity.PatientId] = identity;
        }

        return result;
    }

    public async Task<IReadOnlySet<PatientId>> ExistingAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var list = ids.Distinct().ToList();
        if (list.Count == 0)
        {
            return new HashSet<PatientId>();
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var found = await queries.Db.Patients.AsNoTracking().Where(p => list.Contains(p.Id)).Select(p => p.Id).ToListAsync(cancellationToken);
        return found.ToHashSet();
    }

    public async Task<int> CountAsync(PatientReadingKey? reading, DateOnly? birthDate, CancellationToken cancellationToken)
    {
        var key = reading?.Value;
        if ((reading is null && birthDate is null) || (reading is not null && key is null))
        {
            throw new ArgumentException("読みの鍵か生年月日のどちらかが要ります。", nameof(reading));
        }

        await unitOfWork.BeginAsync(cancellationToken);
        return await queries.Current
            .Where(v => (key == null || v.NameKanaKey == key) && (birthDate == null || v.BirthDate == birthDate))
            .CountAsync(cancellationToken);
    }

    /// <summary>患者の行と今の版（版の番号の最も大きい行）を組にして読む。行は患者IDで組み合わせる（並びに頼らない）。</summary>
    private async Task<List<PatientStandardIdentity>> ReadAsync(IQueryable<PatientRow> patients, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await (from p in patients
                          join v in queries.Current on p.Id equals v.PatientId
                          select new { p.Id, p.PatientNumber, v.Version, v.Name, v.NameKana, v.BirthDate, v.Sex }).ToListAsync(cancellationToken);
        return rows.Select(r => new PatientStandardIdentity(r.Id, new PatientNumber(r.PatientNumber), r.Name, r.NameKana, r.BirthDate, SexCodes.Parse(r.Sex), r.Version)).ToList();
    }
}
