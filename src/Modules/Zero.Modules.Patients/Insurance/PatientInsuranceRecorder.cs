using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Patients.Insurance;

namespace Zero.Modules.Patients;

/// <summary>保険の記録の識別子（二重送信の判定に使う）。空の GUID は作れない。</summary>
public readonly record struct InsuranceRequestId
{
    public InsuranceRequestId(Guid value)
    {
        GuidIdentifier.RequireNotEmpty(value, nameof(InsuranceRequestId));
        Value = value;
    }

    public Guid Value { get; }

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// 記録する保険の内容（insurance.md 4.2節の値の決まりは、口が API と同じ検査で確かめる）。
/// 主保険は <see cref="InsurerNumber"/>・<see cref="InsuredNumber"/>・<see cref="InsuredRelationship"/> が要り、公費は <see cref="PayerNumber"/> が要る。
/// 種類に合わない項目に値があれば誤りになる。
/// </summary>
public sealed record NewInsurance
{
    public required InsuranceKind Kind { get; init; }

    public InsurerNumber? InsurerNumber { get; init; }

    public string? InsuredSymbol { get; init; }

    public string? InsuredNumber { get; init; }

    public string? InsuredBranch { get; init; }

    public InsuredRelationship? InsuredRelationship { get; init; }

    public PublicExpensePayerNumber? PayerNumber { get; init; }

    public PublicExpenseRecipientNumber? RecipientNumber { get; init; }

    public DateOnly? ValidFrom { get; init; }

    public DateOnly? ValidTo { get; init; }

    /// <summary>保険の番号などを出さない。</summary>
    public override string ToString() => $"NewInsurance({Kind})";
}

/// <summary>保険を記録した結果の種類。</summary>
public enum PatientInsuranceRecordKind
{
    /// <summary>新しく記録した。</summary>
    Recorded,

    /// <summary>同じ識別子・同じ職員・同じ中身の記録がすでにある（二重送信）。</summary>
    AlreadyRecorded,

    /// <summary>入力に誤りがある。</summary>
    Invalid,

    /// <summary>同じ番号の有効な保険が、すでに同じ患者にある。</summary>
    Duplicate,

    /// <summary>同じ識別子が別の中身（または別の職員・患者）で使われている。</summary>
    RequestIdReused,

    /// <summary>患者がいない（その医療機関に）。</summary>
    PatientNotFound,
}

/// <summary>保険を記録した結果。保険の番号・期間は持たない（ID・版の番号・種類・誤りの文だけ）。</summary>
public sealed record PatientInsuranceRecordResult
{
    private PatientInsuranceRecordResult(PatientInsuranceRecordKind kind) => Kind = kind;

    public PatientInsuranceRecordKind Kind { get; }

    /// <summary>記録した件（<see cref="PatientInsuranceRecordKind.Duplicate"/> では、すでにある件）。</summary>
    public InsuranceId? InsuranceId { get; private init; }

    public InsuranceVersionId? VersionId { get; private init; }

    public int? Version { get; private init; }

    /// <summary><see cref="PatientInsuranceRecordKind.Invalid"/> のときの項目ごとの誤りの文（決まった文。入力の値を含めない）。</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; private init; }

    internal static PatientInsuranceRecordResult Recorded(InsuranceVersionRow v, bool already) => new(already ? PatientInsuranceRecordKind.AlreadyRecorded : PatientInsuranceRecordKind.Recorded)
    {
        InsuranceId = new InsuranceId(v.InsuranceId),
        VersionId = new InsuranceVersionId(v.Id),
        Version = v.Version,
    };

    internal static PatientInsuranceRecordResult Of(PatientInsuranceRecordKind kind, Guid? insuranceId = null) =>
        new(kind) { InsuranceId = insuranceId is { } id ? new InsuranceId(id) : null };

    internal static PatientInsuranceRecordResult WithErrors(IReadOnlyDictionary<string, string[]> errors) => new(PatientInsuranceRecordKind.Invalid) { Errors = errors };

    public override string ToString() => $"PatientInsuranceRecordResult({Kind})";
}

/// <summary>
/// 保険を記録する公開の口（docs/specs/synthetic-patients.md 8節。架空患者データの生成器 #91 が使う）。処理は insurance.md 5.2節の手順1〜6と同じ確かめ・監査
/// （<c>patient.insurance_recorded</c>）。<c>insurance.record</c> を確かめない（呼ぶ側が確かめる）。呼んでよいアセンブリは Patients と Zero.SyntheticData だけ
/// （構造の試験が確かめる）。口が自分でトランザクションを始めて終える（呼んだ時点で開いていれば <see cref="InvalidOperationException"/>。
/// 確かめの記録の口 <see cref="IPatientInsuranceVerificationRecorder"/> は呼ぶ側に乗るので、形が違う）。
/// </summary>
public interface IPatientInsuranceRecorder
{
    Task<PatientInsuranceRecordResult> RecordAsync(PatientId patient, InsuranceRequestId requestId, NewInsurance input, CancellationToken ct);
}

internal sealed class PatientInsuranceRecorder(PatientsDbContext db, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, ITenantContext tenant) : IPatientInsuranceRecorder
{
    public async Task<PatientInsuranceRecordResult> RecordAsync(PatientId patient, InsuranceRequestId requestId, NewInsurance input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (unitOfWork.IsActive)
        {
            throw new InvalidOperationException("保険の記録の口は、トランザクションが開いている間は呼べません（口が自分で始めて終えます）。");
        }

        var staff = user.StaffId ?? throw new InvalidOperationException("職員でない利用者が保険の操作を呼びました。");
        var kind = InsuranceCodes.Kind(input.Kind);
        var body = PatientBody.Read(ToJson(input), [.. InsuranceEndpoints.ContentFields]);
        var content = InsuranceEndpoints.ReadContent(body, kind);
        if (content is null || body.Errors.Count > 0)
        {
            return PatientInsuranceRecordResult.WithErrors(body.Errors);
        }

        try
        {
            await unitOfWork.BeginAsync(ct);
            if (!await db.Patients.AsNoTracking().AnyAsync(p => p.Id == patient, ct))
            {
                return PatientInsuranceRecordResult.Of(PatientInsuranceRecordKind.PatientNotFound);
            }

            var outcome = await InsuranceCreation.CreateAsync(db, tenant, unitOfWork, recorder, patient, requestId.Value, kind, content, staff, ct);
            switch (outcome.Kind)
            {
                case InsuranceCreateKind.Created:
                    await unitOfWork.CommitAsync(ct);
                    return PatientInsuranceRecordResult.Recorded(outcome.Version!, already: false);
                case InsuranceCreateKind.Same:
                    return PatientInsuranceRecordResult.Recorded(outcome.Version!, already: true);
                case InsuranceCreateKind.Duplicate:
                    return PatientInsuranceRecordResult.Of(PatientInsuranceRecordKind.Duplicate, outcome.DuplicateOf);
                default:
                    return PatientInsuranceRecordResult.Of(PatientInsuranceRecordKind.RequestIdReused);
            }
        }
        finally
        {
            if (unitOfWork.IsActive)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
            }
        }
    }

    /// <summary>API の本文と同じ形にして、API と同じ検査（<see cref="InsuranceEndpoints.ReadContent"/>）に通す（検査の規則を2つ持たない）。</summary>
    private static JsonElement ToJson(NewInsurance input)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Put(string name, string? value)
        {
            if (value is not null)
            {
                map[name] = value;
            }
        }

        Put("insurerNumber", input.InsurerNumber?.Value);
        Put("insuredSymbol", input.InsuredSymbol);
        Put("insuredNumber", input.InsuredNumber);
        Put("insuredBranch", input.InsuredBranch);
        Put("insuredRelationship", input.InsuredRelationship switch { null => null, InsuredRelationship.Insured => "insured", _ => "dependent" });
        Put("payerNumber", input.PayerNumber?.Value);
        Put("recipientNumber", input.RecipientNumber?.Value);
        Put("validFrom", input.ValidFrom?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Put("validTo", input.ValidTo?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        return JsonSerializer.SerializeToElement(map);
    }
}

internal enum InsuranceCreateKind
{
    Created,
    Same,
    Reused,
    Duplicate,
}

/// <summary>件の記録の結果。どの種類でもトランザクションは開いたまま（呼ぶ側がコミットか取り消しで終える）。</summary>
internal sealed record InsuranceCreateOutcome(InsuranceCreateKind Kind, InsuranceVersionRow? Version = null, Guid? DuplicateOf = null);

/// <summary>件の記録の手順（insurance.md 5.2節の手順2〜6。HTTP の記録と <see cref="IPatientInsuranceRecorder"/> で共通）。トランザクションが開いている前提で、コミットしない。</summary>
internal static class InsuranceCreation
{
    public static async Task<InsuranceCreateOutcome> CreateAsync(
        PatientsDbContext db, ITenantContext tenant, IUnitOfWork unitOfWork, IAuditRecorder recorder,
        PatientId id, Guid requestId, string kind, InsuranceVersionRow content, StaffId staff, CancellationToken ct)
    {
        if (await db.Insurances.AsNoTracking().SingleOrDefaultAsync(e => e.RequestId == requestId, ct) is { } existing)
        {
            return await SameAsync(db, existing, id, content, staff, ct);
        }

        await InsuranceEndpoints.LockPatientAsync(db, tenant, id, ct);

        // ロックの下で同じ requestId をもう一度探す（同時に届いた同じ要求の先の方がコミットしていれば、ここで見える。5.2節の手順3）。
        if (await db.Insurances.AsNoTracking().SingleOrDefaultAsync(e => e.RequestId == requestId, ct) is { } first)
        {
            return await SameAsync(db, first, id, content, staff, ct);
        }

        if (await InsuranceEndpoints.DuplicateOfAsync(db, id, content, null, ct) is { } duplicate)
        {
            return new InsuranceCreateOutcome(InsuranceCreateKind.Duplicate, DuplicateOf: duplicate);
        }

        var insurance = new InsuranceRow { Id = Guid.NewGuid(), PatientId = id, Kind = kind, RequestId = requestId, CreatedBy = staff };
        content.Id = Guid.NewGuid();
        content.PatientId = id;
        content.InsuranceId = insurance.Id;
        content.Version = 1;
        content.RecordedBy = staff;
        db.Insurances.Add(insurance);
        db.InsuranceVersions.Add(content);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (InsuranceEndpoints.IsRequestIdViolation(ex))
        {
            // 手順3でも見えない時機の同じ requestId の同時送信：新しいトランザクションで送り直しと同じ扱いにする（5.2節の手順6）。
            await unitOfWork.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            await unitOfWork.BeginAsync(ct);
            var winner = await db.Insurances.AsNoTracking().SingleAsync(e => e.RequestId == requestId, ct);
            return await SameAsync(db, winner, id, content, staff, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.PatientInsuranceRecorded, AuditOutcome.Succeeded)
        {
            Patient = insurance.PatientId, Target = new AuditTarget(AuditTargetType.Insurance, AuditTargetId.From(insurance.Id)),
        });
        var saved = await db.InsuranceVersions.AsNoTracking().SingleAsync(v => v.Id == content.Id, ct);
        return new InsuranceCreateOutcome(InsuranceCreateKind.Created, saved);
    }

    /// <summary>同じ requestId の件がある：同じ職員・同じ患者・同じ種類・版1と同じ中身なら今の版（二重送信）、違えば識別子の使い回し（5.2節の手順2）。</summary>
    private static async Task<InsuranceCreateOutcome> SameAsync(PatientsDbContext db, InsuranceRow existing, PatientId patient, InsuranceVersionRow content, StaffId staff, CancellationToken ct)
    {
        var versions = await InsuranceEndpoints.VersionsOfAsync(db, existing.Id, existing.PatientId, ct);
        if (existing.PatientId == patient && existing.Kind == content.Kind && existing.CreatedBy == staff && versions.Count > 0 && versions[0].SameContent(content))
        {
            return new InsuranceCreateOutcome(InsuranceCreateKind.Same, versions[^1]);
        }

        return new InsuranceCreateOutcome(InsuranceCreateKind.Reused);
    }
}
