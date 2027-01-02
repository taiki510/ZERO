using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.Patients;

/// <summary>
/// 患者の登録の公開の口（docs/specs/patients.md 7.1節、docs/specs/synthetic-patients.md 4節）。HTTP の登録と、架空患者データの生成器（#91）だけが呼ぶ。
/// <c>patient.register</c> の権限を確かめない（呼ぶ側が当てる）。呼んでよいアセンブリは Patients と Zero.SyntheticData だけ（構造の試験が確かめる）。
/// 口が自分でトランザクションを始めて終える（二重送信・同時の登録の取り消してやり直す手順があるため、呼ぶ側のトランザクションには乗れない。
/// 呼んだ時点でトランザクションが開いていれば <see cref="InvalidOperationException"/>）。いまの医療機関と職員は ITenantContext・ICurrentUser から取る。
/// </summary>
public interface IPatientRegistrar
{
    /// <summary>登録する。処理は patients.md 5.1節の手順1〜8と同じ。結果は <see cref="PatientRegistrationResult.Kind"/> で分ける。</summary>
    Task<PatientRegistrationResult> RegisterAsync(PatientRegistrationRequestId requestId, NewPatient input, DuplicateDecision? decision, CancellationToken ct);
}

/// <summary>登録の識別子（二重送信の判定に使う）。空の GUID は作れない。</summary>
public readonly record struct PatientRegistrationRequestId
{
    public PatientRegistrationRequestId(Guid value)
    {
        GuidIdentifier.RequireNotEmpty(value, nameof(PatientRegistrationRequestId));
        Value = value;
    }

    public Guid Value { get; }

    public override string ToString() => Value.ToString("D");
}

/// <summary>登録の結果の種類。</summary>
public enum PatientRegistrationKind
{
    /// <summary>新しく登録した。</summary>
    Registered,

    /// <summary>同じ識別子・同じ職員・同じ中身の登録がすでにある（二重送信）。</summary>
    AlreadyRegistered,

    /// <summary>入力に誤りがある。</summary>
    Invalid,

    /// <summary>同じ読みと生年月日の患者がいて、見せた候補に含まれていない。何も登録していない。</summary>
    DuplicateCandidates,

    /// <summary>同じ識別子が別の中身（または別の職員）で使われている。</summary>
    RequestIdReused,

    /// <summary>戻した環境・取り込んだ医療機関で、患者番号の確かめ（運用者の <c>--confirm-patient-number</c>）が済んでいない。何も登録していない。</summary>
    PatientNumberNotConfirmed,
}

/// <summary>
/// 登録の結果。氏名などの患者情報は持たない（ID・番号・版・誤りの文・候補の ID だけ）。
/// <see cref="ToString"/> は値を伏せる。
/// </summary>
public sealed record PatientRegistrationResult
{
    private PatientRegistrationResult(PatientRegistrationKind kind) => Kind = kind;

    public PatientRegistrationKind Kind { get; }

    /// <summary><see cref="PatientRegistrationKind.Registered"/>・<see cref="PatientRegistrationKind.AlreadyRegistered"/>、
    /// 同じ職員の <see cref="PatientRegistrationKind.RequestIdReused"/> のときの患者。</summary>
    public PatientId? PatientId { get; private init; }

    public PatientNumber? PatientNumber { get; private init; }

    public Guid? DemographicsVersionId { get; private init; }

    public int? DemographicsVersion { get; private init; }

    /// <summary><see cref="PatientRegistrationKind.Invalid"/> のときの項目ごとの誤りの文（決まった文。入力の値を含めない）。</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; private init; }

    /// <summary><see cref="PatientRegistrationKind.DuplicateCandidates"/> のときの候補の患者ID（多いときは先頭の50件）。</summary>
    public IReadOnlyList<PatientId>? CandidatePatientIds { get; private init; }

    public bool Truncated { get; private init; }

    internal static PatientRegistrationResult Created(PatientRow patient, DemographicsVersionRow version, bool already) => new(already ? PatientRegistrationKind.AlreadyRegistered : PatientRegistrationKind.Registered)
    {
        PatientId = patient.Id,
        PatientNumber = new PatientNumber(patient.PatientNumber),
        DemographicsVersionId = version.Id,
        DemographicsVersion = version.Version,
    };

    internal static PatientRegistrationResult WithErrors(IReadOnlyDictionary<string, string[]> errors) => new(PatientRegistrationKind.Invalid) { Errors = errors };

    internal static PatientRegistrationResult Candidates(IReadOnlyList<PatientId> shown, bool truncated) =>
        new(PatientRegistrationKind.DuplicateCandidates) { CandidatePatientIds = shown, Truncated = truncated };

    internal static PatientRegistrationResult Reused(PatientRow? registered) => new(PatientRegistrationKind.RequestIdReused)
    {
        PatientId = registered?.Id,
        PatientNumber = registered is null ? null : new PatientNumber(registered.PatientNumber),
    };

    internal static PatientRegistrationResult NumberNotConfirmed() => new(PatientRegistrationKind.PatientNumberNotConfirmed);

    public override string ToString() => $"PatientRegistrationResult({Kind})";
}

/// <summary>登録の口の DI の登録（生成器の容器のための狭い登録。HTTP の部品も職員の名簿も要らない）。</summary>
public static class PatientRegistrarServices
{
    /// <summary>
    /// 登録の口と、それに要る DbContext・読みを登録する。AddZeroKernel と AddAuditModule の後に呼ぶ。ICurrentUser は呼ぶ側が登録する。
    /// AddPatientsModule も同じ登録をする（重ねて呼んでよい）。
    /// </summary>
    public static IServiceCollection AddPatientRegistrar(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        if (!services.Any(d => d.ServiceType == typeof(PatientsDbContext)))
        {
            services.AddTenantScopedDbContext<PatientsDbContext>(
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", PatientsModule.Schema),
                options => options.UseSnakeCaseNamingConvention());
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<PatientCoreQueries>();
        services.TryAddScoped<IPatientRegistrar, PatientRegistrar>();
        services.TryAddScoped<IPatientInsuranceRecorder, PatientInsuranceRecorder>(); // 保険・アレルギーの記録の口（#91 SD-2。生成器だけが呼ぶ）
        services.TryAddScoped<IPatientAllergyRecorder, PatientAllergyRecorder>();
        return services;
    }
}

/// <summary>登録の口の本体（docs/specs/patients.md 5.1節、synthetic-patients.md 4節）。</summary>
internal sealed class PatientRegistrar(PatientCoreQueries queries, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user, ITenantContext tenant) : IPatientRegistrar
{
    public const int CandidatesShown = 50;

    public async Task<PatientRegistrationResult> RegisterAsync(PatientRegistrationRequestId requestId, NewPatient input, DuplicateDecision? decision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (unitOfWork.IsActive)
        {
            throw new InvalidOperationException("患者の登録の口は、トランザクションが開いている間は呼べません（口が自分で始めて終えます）。");
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var demographics = DemographicsInput.Validate(input, queries.Today, errors);
        if (demographics is null)
        {
            return PatientRegistrationResult.WithErrors(errors);
        }

        var staff = user.StaffId ?? throw new InvalidOperationException("職員でない利用者が患者の操作を呼びました。");
        var decided = decision?.CandidatePatientIds.ToHashSet();
        try
        {
            return await RegisterCoreAsync(requestId.Value, demographics, decided, staff, ct);
        }
        finally
        {
            if (unitOfWork.IsActive)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                queries.Db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<PatientRegistrationResult> RegisterCoreAsync(Guid requestId, Demographics demographics, HashSet<PatientId>? decided, StaffId staff, CancellationToken ct)
    {
        var db = queries.Db;
        await unitOfWork.BeginAsync(ct);
        if (await ByRequestIdAsync(requestId, ct) is { } existing)
        {
            return await SameRequestAsync(existing, demographics, staff, ct);
        }

        // 患者番号の門（db-backup-restore.md 6.3）。送り直しには前の結果を返すので、手順2の後に見る。候補の前に見るのは、登録できないのに
        // ほかの患者の情報を見せない（閲覧の記録も残さない）ため。連番を進めるのと同じトランザクションの中にある。
        if (!await PatientNumberDoor.IsOpenAsync(unitOfWork, tenant.Required, ct))
        {
            await unitOfWork.RollbackAsync(ct);
            // 手順2との間に、同じ requestId の登録が終わっていることはない（門が閉じている間は誰も登録できない）。
            return PatientRegistrationResult.NumberNotConfirmed();
        }

        // 手順3：ロックの前の確かめ。候補があり、見せた候補のすべてを含む「別人として登録」がなければ、何も登録しない。
        var candidates = await queries.CandidatesAsync(demographics.NameKanaKey, demographics.BirthDate, null, ct);
        if (candidates.Count > 0 && (decided is null || !candidates.All(decided.Contains)))
        {
            // 同じ requestId の同時の要求が、手順2と手順3の照会のあいだにコミットすると、その患者が候補に見える（READ COMMITTED は
            // 照会ごとに見え方が新しくなる）。候補を返す前に同じ requestId をもう一度探し、あれば手順2と同じ扱いにする（#380 の CI で見つけた競合）。
            if (await ByRequestIdAsync(requestId, ct) is { } registeredMeanwhile)
            {
                return await SameRequestAsync(registeredMeanwhile, demographics, staff, ct);
            }

            recorder.Record(new AuditEvent(AuditAction.PatientSearched, AuditOutcome.Succeeded));
            await unitOfWork.CommitAsync(ct);
            return CandidatesResult(candidates);
        }

        // 手順4：連番の行をロックして本体を得る。ここから同じ医療機関の登録は1件ずつになる。
        // 医療機関はいまの医療機関（ITenantContext）から取り、パラメータで渡す。行単位のセキュリティの WITH CHECK も、別の医療機関の行を拒む。
        var tenantId = tenant.Required.Value;
        var numberBody = await db.Database.SqlQuery<long>($"""
            INSERT INTO patients.patient_number_counter (tenant_id, last_body)
            VALUES ({tenantId}, 1)
            ON CONFLICT (tenant_id) DO UPDATE SET last_body = patients.patient_number_counter.last_body + 1
            RETURNING last_body AS "Value"
            """).ToListAsync(ct);

        // 手順5：ロックの下でもう一度確かめる（同じ requestId の同時の要求、待つ間に登録された候補）。
        if (await ByRequestIdAsync(requestId, ct) is not null)
        {
            await unitOfWork.RollbackAsync(ct);
            return await AgainAsync(requestId, demographics, staff, ct);
        }

        candidates = await queries.CandidatesAsync(demographics.NameKanaKey, demographics.BirthDate, null, ct);
        if (candidates.Count > 0 && (decided is null || !candidates.All(decided.Contains)))
        {
            await recorder.RecordFailureAsync(new AuditEvent(AuditAction.PatientSearched, AuditOutcome.Succeeded), CancellationToken.None);
            return CandidatesResult(candidates);
        }

        // 手順6：患者・版1・見せた候補を書く。
        var patient = new PatientRow
        {
            Id = PatientId.New(),
            PatientNumber = PatientNumber.FromBody(numberBody.Single()).Value,
            RegistrationRequestId = requestId,
            DuplicateCheck = candidates.Count == 0 ? "no_candidates" : "registered_as_distinct",
            RegisteredBy = staff,
        };
        var version = NewVersion(patient.Id, 1, PatientChangeKind.Registration, demographics, null, staff);
        db.Patients.Add(patient);
        db.Versions.Add(version);
        foreach (var candidate in candidates)
        {
            db.DismissedCandidates.Add(new DismissedCandidateRow { PatientId = patient.Id, CandidatePatientId = candidate });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // 手順8：手順5でも見えない時機の同時送信。手順2と同じ扱いに読み替える。
            await unitOfWork.RollbackAsync(ct);
            // 取り消した行を変更の追跡に残さない（同じ範囲で続けて呼ぶ生成器が、同時に流れたときに追加済みの行を再び書こうとして止まらないように。#845 のレビュー R1）。
            db.ChangeTracker.Clear();
            return await AgainAsync(requestId, demographics, staff, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.PatientRegistered, AuditOutcome.Succeeded) { Patient = patient.Id, Target = AuditTarget.OfPatient(patient.Id) });
        await unitOfWork.CommitAsync(ct);
        return PatientRegistrationResult.Created(patient, version, already: false);
    }

    private static PatientRegistrationResult CandidatesResult(List<PatientId> candidates) =>
        PatientRegistrationResult.Candidates(candidates.Take(CandidatesShown).ToList(), candidates.Count > CandidatesShown);

    private Task<PatientRow?> ByRequestIdAsync(Guid requestId, CancellationToken ct) =>
        queries.Db.Patients.AsNoTracking().SingleOrDefaultAsync(p => p.RegistrationRequestId == requestId, ct);

    private async Task<PatientRegistrationResult> AgainAsync(Guid requestId, Demographics demographics, StaffId staff, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var existing = await ByRequestIdAsync(requestId, ct)
            ?? throw new InvalidOperationException("同じ登録の識別子の患者が見つかりません。");
        return await SameRequestAsync(existing, demographics, staff, ct);
    }

    /// <summary>手順2：同じ requestId の患者がいる。中身と職員が同じなら既存の患者（監査は足さない）、違えば識別子の使い回し。</summary>
    private async Task<PatientRegistrationResult> SameRequestAsync(PatientRow existing, Demographics demographics, StaffId staff, CancellationToken ct)
    {
        var first = await queries.Db.Versions.AsNoTracking().SingleAsync(v => v.PatientId == existing.Id && v.Version == 1, ct);
        var stored = PatientQueries.ToDemographics(first);
        if (existing.RegisteredBy == staff && stored.SameIdentity(demographics) && stored.SameContact(demographics))
        {
            await unitOfWork.RollbackAsync(ct);
            return PatientRegistrationResult.Created(existing, first, already: true);
        }

        await unitOfWork.RollbackAsync(ct);
        return PatientRegistrationResult.Reused(existing.RegisteredBy == staff ? existing : null);
    }

    internal static DemographicsVersionRow NewVersion(PatientId patient, int number, string kind, Demographics d, string? reason, StaffId staff) => new()
    {
        Id = Guid.NewGuid(),
        PatientId = patient,
        Version = number,
        ChangeKind = kind,
        Name = d.Name,
        NameKana = d.NameKana,
        NameKanaKey = d.NameKanaKey,
        BirthDate = d.BirthDate,
        Sex = SexCodes.Code(d.Sex),
        PostalCode = d.PostalCode,
        Address = d.Address,
        Phone = d.Phone,
        Reason = reason,
        RecordedBy = staff,
    };
}
