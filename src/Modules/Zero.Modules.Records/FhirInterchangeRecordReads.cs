using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>記録の種類（records.clinical_record.record_type の CHECK と同じ符号。今は医師の SOAP だけ）。</summary>
public enum ClinicalRecordType
{
    PhysicianSoap,
}

/// <summary>
/// FHIR の往復変換（#307、docs/specs/fhir-interchange.md 4.4）のための記録の読みの口。読み取りだけ。
/// 操作の権限も閲覧の記録も確かめない（呼ぶ側の運用者の手順 <c>--export-fhir</c> が監査を受け持つ）。サーバーの DI の容器には登録しない
/// （<see cref="RecordsFhirInterchange.AddRecordsFhirInterchange"/> を呼ぶのは運用者の手順の容器だけ。ADR-0040、T-U3・T-U4）。
/// 医療機関は作業の単位の <see cref="ITenantContext"/> だけから決まる。呼ぶ側のトランザクションの中で呼ぶ。
/// </summary>
public interface IFhirInterchangeRecordReads
{
    /// <summary>
    /// 患者の、確定した版を持つ記録（取消を含む）を、記録の作成の順（同じ時刻なら記録IDの順）に。確定した版のない記録（下書きだけ）と、
    /// 下書き（確定していない訂正を含む）は返さない。いまの医療機関にいない患者なら空。
    /// </summary>
    Task<IReadOnlyList<RecordInterchangeSnapshot>> ListForPatientAsync(PatientId patient, CancellationToken ct);
}

/// <summary>記録の往復変換の写し。<paramref name="Versions"/> は確定した版の番号の順で1から欠けなく続く。</summary>
public sealed record RecordInterchangeSnapshot(
    RecordId RecordId,
    PatientId PatientId,
    EncounterId EncounterId,
    ClinicalRecordType RecordType,
    StaffId Author,
    DateTimeOffset CreatedAt,
    IReadOnlyList<RecordVersionSnapshot> Versions,
    RecordVoidingSnapshot? Voiding);

/// <summary>
/// 確定した版の写し。版の行のID（record_version.id）は書き出さない（5.4）ので持たない（読み直しで作れず、比べもしないため）。
/// 置き換えた版の番号（supersedes_version_number）は、版の番号の一つ前であることを読みの口で確かめ、番号の並びで表す。
/// </summary>
public sealed record RecordVersionSnapshot(
    int VersionNumber,
    string? CorrectionReason,
    string Subjective,
    string Objective,
    string Assessment,
    string Plan,
    DateTimeOffset ClinicalAt,
    DateTimeOffset FinalizedAt,
    StaffId FinalizedBy,
    int PatientDemographicsVersion);

/// <summary>取消の写し。</summary>
public sealed record RecordVoidingSnapshot(int VoidedVersionNumber, string Reason, DateTimeOffset VoidedAt, StaffId VoidedBy);

/// <summary>往復変換の口の登録（4.4）。<c>AddRecordsModule()</c>・<c>AddRecordsPortability()</c> からは呼ばない。</summary>
public static class RecordsFhirInterchange
{
    /// <summary>往復変換の読みの口と、読みに要る DbContext を登録する。AddZeroKernel の後に呼ぶ。呼ぶのは運用者の手順 --export-fhir の容器だけ。</summary>
    public static IServiceCollection AddRecordsFhirInterchange(this IServiceCollection services)
    {
        services.AddTenantScopedDbContext<RecordsDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", RecordsModule.Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<IFhirInterchangeRecordReads, FhirInterchangeRecordReads>();
        return services;
    }

    internal static ClinicalRecordType ParseRecordType(string code) => code switch
    {
        "physician_soap" => ClinicalRecordType.PhysicianSoap,
        _ => throw new InvalidOperationException("記録の種類の符号が一覧にありません。"),
    };
}

internal sealed class FhirInterchangeRecordReads(RecordsDbContext db, ITenantContext tenantContext) : IFhirInterchangeRecordReads
{
    public async Task<IReadOnlyList<RecordInterchangeSnapshot>> ListForPatientAsync(PatientId patient, CancellationToken ct)
    {
        _ = tenantContext.Required; // 医療機関を設定していなければ失敗する（全医療機関を読まない）
        var records = await db.Records.AsNoTracking()
            // 追記（#548）は FHIR の往復変換の範囲の外（record-addenda.md 12節の3。DocumentReference の relatesTo で元を指す形は往復変換のチケットで決める）。
            .Where(r => r.PatientId == patient && r.RecordType == RecordCodes.PhysicianSoap && db.Versions.Any(v => v.RecordId == r.Id))
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .ToListAsync(ct);
        if (records.Count == 0)
        {
            return [];
        }

        var ids = records.Select(r => r.Id).ToList();
        var versions = (await db.Versions.AsNoTracking().Where(v => ids.Contains(v.RecordId)).ToListAsync(ct))
            .GroupBy(v => v.RecordId).ToDictionary(g => g.Key, g => g.OrderBy(v => v.VersionNumber).ToList());
        var voidings = await db.Voidings.AsNoTracking().Where(v => ids.Contains(v.RecordId)).ToDictionaryAsync(v => v.RecordId, ct);

        var quotations = (await db.VersionQuotations.AsNoTracking().Where(q => q.PatientId == patient && ids.Contains(q.RecordId)).OrderBy(q => q.Position).ToListAsync(ct))
            .ToLookup(q => q.VersionId);

        var result = new List<RecordInterchangeSnapshot>(records.Count);
        foreach (var r in records)
        {
            // 受付なしの記録（M3）はまだない（CHECK）。足すときは EncounterId を null 可にし、context.encounter を出さない形にする（4.4）。
            var encounter = r.EncounterId ?? throw new InvalidOperationException("受付のない記録はまだ FHIR に書き出せません。");
            var rows = versions[r.Id];
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].VersionNumber != i + 1 || rows[i].PatientId != r.PatientId || rows[i].Author != r.Author
                    || rows[i].SupersedesVersionNumber != (i == 0 ? null : i))
                {
                    throw new InvalidOperationException("確定した版の番号が1から欠けなく続いていないか、記録の行と食い違っています。");
                }
            }

            RecordVoidingSnapshot? voiding = null;
            if (voidings.TryGetValue(r.Id, out var v))
            {
                if (v.PatientId != r.PatientId || v.Author != r.Author)
                {
                    throw new InvalidOperationException("取消の行が記録の行と食い違っています。");
                }

                voiding = new RecordVoidingSnapshot(v.VoidedVersionNumber, v.Reason, v.VoidedAt, v.VoidedBy);
            }

            result.Add(new RecordInterchangeSnapshot(
                r.Id,
                r.PatientId,
                encounter,
                RecordsFhirInterchange.ParseRecordType(r.RecordType),
                r.Author,
                r.CreatedAt,
                rows.Select(x => new RecordVersionSnapshot(
                    x.VersionNumber, x.CorrectionReason, x.Subjective, ObjectiveWithQuotations(x, quotations[x.Id]), x.Assessment, x.Plan,
                    x.ClinicalAt, x.FinalizedAt, x.FinalizedBy, x.PatientDemographicsVersion)).ToList(),
                voiding));
        }

        return result;
    }

    /// <summary>
    /// O の文の後に、版の引用を1件1行の文で足す（record-quotations.md 6.5）。出所が今も変わっていないかは書かない（版の中身だけを出す）。職員は、ほかの項目と同じく
    /// Practitioner の参照で書く（往復変換は職員の氏名を持たない）。検査会社の名前は Orders が持つので書かず、採取日で示す。
    /// </summary>
    private static string ObjectiveWithQuotations(RecordVersionRow version, IEnumerable<RecordVersionQuotationRow> quotations)
    {
        var lines = quotations.Select(q => QuotationText.Format(q, staff => "Practitioner/" + staff.Value.ToString("D"), _ => null));
        return string.Join('\n', version.Objective.Length == 0 ? lines : lines.Prepend(version.Objective));
    }
}
