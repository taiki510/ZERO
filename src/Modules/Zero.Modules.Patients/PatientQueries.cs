using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;

namespace Zero.Modules.Patients;

/// <summary>
/// 登録の口が使う読み（DbContext だけで閉じる。職員の名簿 IStaffDirectory を要らない。synthetic-patients.md 4節）。
/// 作業の単位のトランザクションの中で呼ぶ。
/// </summary>
internal class PatientCoreQueries(PatientsDbContext db, TimeProvider clock)
{
    public PatientsDbContext Db => db;

    public DateOnly Today => DemographicsInput.Today(clock);

    /// <summary>患者ごとの今の版（version の最も大きい行）。</summary>
    public IQueryable<DemographicsVersionRow> Current =>
        db.Versions.AsNoTracking().Where(v => !db.Versions.Any(n => n.PatientId == v.PatientId && n.Version > v.Version));

    public static Demographics ToDemographics(DemographicsVersionRow v)
    {
        return new Demographics(v.Name, v.NameKana, v.NameKanaKey, v.BirthDate, SexCodes.Parse(v.Sex), v.PostalCode, v.Address, v.Phone);
    }

    /// <summary>読みの鍵と生年月日が一致する、今の版の患者（登録の重複の候補。5.1節）。</summary>
    public Task<List<PatientId>> CandidatesAsync(string kanaKey, DateOnly birthDate, PatientId? exclude, CancellationToken ct) =>
        Current.Where(v => v.NameKanaKey == kanaKey && v.BirthDate == birthDate && (exclude == null || v.PatientId != exclude))
            .OrderBy(v => v.PatientId).Select(v => v.PatientId).ToListAsync(ct);
}

/// <summary>今の版・識別情報の行・印の読み出し（docs/specs/patients.md 4.8・5.3節）。作業の単位のトランザクションの中で呼ぶ。</summary>
internal sealed class PatientQueries(PatientsDbContext context, IStaffDirectory staffDirectory, TimeProvider clock) : PatientCoreQueries(context, clock)
{

    /// <summary>有効な印（組ごとに最も新しい回で、外した記録のないもの）。</summary>
    public IQueryable<IdentityLinkRow> ActiveLinks =>
        Db.IdentityLinks.AsNoTracking().Where(l =>
            !Db.IdentityLinks.Any(n => n.PatientLow == l.PatientLow && n.PatientHigh == l.PatientHigh && n.Generation > l.Generation)
            && !Db.IdentityLinkRemovals.Any(r => r.LinkId == l.Id));

    public Task<PatientRow?> FindPatientAsync(PatientId id, CancellationToken ct) =>
        Db.Patients.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);

    public Task<DemographicsVersionRow?> CurrentOfAsync(PatientId id, CancellationToken ct) =>
        Db.Versions.AsNoTracking().Where(v => v.PatientId == id).OrderByDescending(v => v.Version).FirstOrDefaultAsync(ct);

    /// <summary>
    /// 識別情報の行（番号・氏名・カナ・生年月日・年齢・性別・同じ読みの印・有効な印の有無）を、患者ごとに作る。
    /// 住所・電話番号・理由は入れない（患者を開く前の一覧。5節の共通の決まり）。
    /// </summary>
    public async Task<Dictionary<PatientId, IdentityRow>> IdentityRowsAsync(IReadOnlyCollection<PatientId> patients, CancellationToken ct)
    {
        var ids = patients.Distinct().ToList();
        var result = new Dictionary<PatientId, IdentityRow>();
        if (ids.Count == 0)
        {
            return result;
        }

        var rows = await (from v in Current
                          join p in Db.Patients.AsNoTracking() on v.PatientId equals p.Id
                          where ids.Contains(v.PatientId)
                          select new { Version = v, p.PatientNumber }).ToListAsync(ct);
        var keys = rows.Select(r => r.Version.NameKanaKey).Distinct().ToList();
        var sameKey = await Current.Where(v => keys.Contains(v.NameKanaKey)).Select(v => new { v.PatientId, v.NameKanaKey }).ToListAsync(ct);
        var linked = await LinkedPatientsAsync(ids, ct);
        var today = Today;
        foreach (var r in rows)
        {
            var v = r.Version;
            result[v.PatientId] = new IdentityRow(
                v.PatientId.Value,
                r.PatientNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
                v.Name,
                v.NameKana,
                v.BirthDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                DemographicsInput.Age(v.BirthDate, today),
                v.Sex,
                sameKey.Any(o => o.NameKanaKey == v.NameKanaKey && o.PatientId != v.PatientId),
                linked.ContainsKey(v.PatientId));
        }

        return result;
    }

    /// <summary>患者ごとの、有効な印（相手の患者と印の行）。</summary>
    public async Task<Dictionary<PatientId, List<(IdentityLinkRow Link, PatientId Other)>>> LinkedPatientsAsync(IReadOnlyCollection<PatientId> patients, CancellationToken ct)
    {
        var ids = patients.ToList();
        var links = await ActiveLinks.Where(l => ids.Contains(l.PatientLow) || ids.Contains(l.PatientHigh)).ToListAsync(ct);
        var result = new Dictionary<PatientId, List<(IdentityLinkRow, PatientId)>>();
        foreach (var link in links)
        {
            foreach (var (self, other) in new[] { (link.PatientLow, link.PatientHigh), (link.PatientHigh, link.PatientLow) })
            {
                if (!ids.Contains(self))
                {
                    continue;
                }

                if (!result.TryGetValue(self, out var list))
                {
                    list = [];
                    result[self] = list;
                }

                list.Add((link, other));
            }
        }

        return result;
    }

    /// <summary>職員の表示名（引けない職員は null）。</summary>
    public async Task<Func<StaffId, StaffRef>> StaffRefsAsync(IEnumerable<StaffId> staff, CancellationToken ct)
    {
        var names = await staffDirectory.GetDisplayNamesAsync(staff.Distinct().ToList(), ct);
        return id => new StaffRef(id.Value, names.TryGetValue(id, out var name) ? name : null);
    }

}

/// <summary>識別情報の行（検索の結果・候補・一覧で共通。docs/specs/patients.md 5.3節）。</summary>
internal sealed record IdentityRow(Guid PatientId, string PatientNumber, string Name, string NameKana, string BirthDate, int Age, string Sex, bool HasSameKana, bool HasActiveIdentityLink);

/// <summary>職員の参照（職員IDと表示名）。</summary>
internal sealed record StaffRef(Guid StaffId, string? DisplayName);
