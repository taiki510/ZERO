using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.Patients.Insurance;

/// <summary>保険の公開の読みの口（insurance.md 7.1節）。どのメソッドも患者と組で引き、組が合わなければ「ない」。監査は積まない。</summary>
internal sealed class PatientInsuranceDirectory(PatientQueries queries, IUnitOfWork unitOfWork) : IPatientInsuranceDirectory
{
    private PatientsDbContext Db => queries.Db;

    public async Task<IReadOnlyList<PatientInsurance>> ListActiveAsync(PatientId patient, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var insurances = await Db.Insurances.AsNoTracking().Where(e => e.PatientId == patient).ToListAsync(cancellationToken);
        var current = (await InsuranceEndpoints.CurrentVersionsAsync(Db, patient, cancellationToken)).ToDictionary(v => v.InsuranceId);
        var result = new List<PatientInsurance>();
        foreach (var insurance in insurances.OrderBy(e => e.Kind == InsuranceCodes.Medical ? 0 : 1).ThenBy(e => e.CreatedAt).ThenBy(e => e.Id))
        {
            if (current.TryGetValue(insurance.Id, out var version) && version.Status == InsuranceCodes.Active)
            {
                result.Add(new PatientInsurance(InsuranceId.From(insurance.Id), patient, InsuranceCodes.Kind(insurance.Kind), version.ToPublic(), await LastVerificationAsync(insurance, cancellationToken)));
            }
        }

        return result;
    }

    public async Task<PatientInsurance?> GetAsync(PatientId patient, InsuranceId insurance, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var row = await Db.Insurances.AsNoTracking().SingleOrDefaultAsync(e => e.Id == insurance.Value && e.PatientId == patient, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var versions = await InsuranceEndpoints.VersionsOfAsync(Db, row.Id, patient, cancellationToken);
        return new PatientInsurance(insurance, patient, InsuranceCodes.Kind(row.Kind), versions[^1].ToPublic(), await LastVerificationAsync(row, cancellationToken));
    }

    public async Task<PatientInsuranceVersion?> GetVersionAsync(PatientId patient, InsuranceVersionId version, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var row = await Db.InsuranceVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == version.Value && v.PatientId == patient, cancellationToken);
        return row?.ToPublic();
    }

    public async Task<IReadOnlyDictionary<InsuranceVersionId, InsuranceVersionCheck>> CheckVersionsAsync(PatientId patient, IReadOnlyCollection<InsuranceVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var result = new Dictionary<InsuranceVersionId, InsuranceVersionCheck>();
        if (versions.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var ids = versions.Select(v => v.Value).Distinct().ToList();
        var rows = await Db.InsuranceVersions.AsNoTracking().Where(v => ids.Contains(v.Id) && v.PatientId == patient).ToListAsync(cancellationToken);
        var insuranceIds = rows.Select(r => r.InsuranceId).Distinct().ToList();
        var heads = (await Db.InsuranceVersions.AsNoTracking().Where(v => insuranceIds.Contains(v.InsuranceId) && v.PatientId == patient).ToListAsync(cancellationToken))
            .GroupBy(v => v.InsuranceId).ToDictionary(g => g.Key, g => g.MaxBy(v => v.Version)!);
        foreach (var row in rows)
        {
            var head = heads[row.InsuranceId];
            result[InsuranceVersionId.From(row.Id)] = new InsuranceVersionCheck(
                InsuranceVersionId.From(row.Id), InsuranceId.From(row.InsuranceId), InsuranceCodes.Kind(row.Kind), head.Id == row.Id, head.Status == InsuranceCodes.Retracted);
        }

        return result;
    }

    public async Task<IReadOnlyList<InsuranceHead>> ListHeadsAsync(IReadOnlyCollection<PatientId> patients, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patients);
        if (patients.Count == 0)
        {
            return [];
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var ids = patients.Distinct().ToList();
        var versions = Db.InsuranceVersions.AsNoTracking();
        var heads = await versions
            .Where(v => ids.Contains(v.PatientId) && !versions.Any(n => n.InsuranceId == v.InsuranceId && n.Version > v.Version))
            .Select(v => new { v.Id, v.InsuranceId, v.PatientId, v.Kind, v.Status })
            .ToListAsync(cancellationToken);
        return heads
            .OrderBy(h => h.PatientId.Value).ThenBy(h => h.InsuranceId)
            .Select(h => new InsuranceHead(InsuranceId.From(h.InsuranceId), h.PatientId, InsuranceCodes.Kind(h.Kind), InsuranceVersionId.From(h.Id), h.Status == InsuranceCodes.Retracted))
            .ToList();
    }

    private async Task<InsuranceLastVerification?> LastVerificationAsync(InsuranceRow insurance, CancellationToken ct)
    {
        var last = await Db.InsuranceVerifications.AsNoTracking().Where(v => v.InsuranceId == insurance.Id && v.PatientId == insurance.PatientId)
            .OrderByDescending(v => v.VerifiedOn).ThenByDescending(v => v.RecordedAt).FirstOrDefaultAsync(ct);
        return last is null ? null : new InsuranceLastVerification(last.VerifiedOn, InsuranceCodes.Method(last.Method), last.RecordedAt, last.RecordedBy);
    }
}

/// <summary>確かめの記録を書く公開の口（insurance.md 3.3・7.1節）。操作の権限を確かめない（呼ぶ側が確かめる）。呼ぶ側のトランザクションに乗り、コミットしない。</summary>
internal sealed class PatientInsuranceVerificationRecorder(PatientQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, TimeProvider clock)
    : IPatientInsuranceVerificationRecorder
{
    public async Task<InsuranceVerificationResult> RecordAsync(
        PatientId patient, InsuranceId insurance, DateOnly verifiedOn, InsuranceVerificationMethod method, Guid requestId, CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty)
        {
            throw new ArgumentException("要求の識別子に空の GUID は使えません。", nameof(requestId));
        }

        var staff = user.StaffId ?? throw new InvalidOperationException("職員でない利用者が保険の確かめを記録しようとしました。");
        await unitOfWork.BeginAsync(cancellationToken);
        var row = await queries.Db.Insurances.AsNoTracking().SingleOrDefaultAsync(e => e.Id == insurance.Value && e.PatientId == patient, cancellationToken);
        if (row is null)
        {
            return new InsuranceVerificationResult(InsuranceVerificationOutcome.NotFound, null);
        }

        if (verifiedOn > InsuranceEndpoints.Today(clock))
        {
            return new InsuranceVerificationResult(InsuranceVerificationOutcome.FutureDate, null);
        }

        var result = await InsuranceVerificationWriter.WriteAsync(queries.Db, recorder, row, verifiedOn, InsuranceCodes.Method(method), requestId, staff, cancellationToken);
        return new InsuranceVerificationResult(result.Outcome, result.Row?.Id);
    }
}
