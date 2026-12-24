using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 台帳の登録と、登録の前の確かめ・台帳の検索の API（docs/specs/care-enrollment.md 6節、care-followup.md 6.5・8.1・8.2節）。患者の鍵は本文に入れ、URL に出さない（8.1節の注）。
/// 登録は2段：(1) POST /source-patients/lookup で連携元の患者の表示と似た患者の数を見て（確かめの行が残る）、(2) POST /enrollments に、その行のID（lookupId）と見た5項目を送る。
/// サーバーは、行が同じ職員・同じ患者の期限内のものであることと、引き直した連携元の患者の5項目が見た値と同じことを確かめてから登録を作る（HZ-001・002・215）。
/// </summary>
internal static class CareEnrollmentEndpoints
{
    private static readonly string Active = CareCodes.Code(EnrollmentStatus.Active);

    /// <summary>確かめてから登録できる時間（care-enrollment.md 6.2 の5。30分は【推測】）。時刻は、行の時刻と同じ DB の時計で比べる。</summary>
    internal static readonly TimeSpan ConfirmationLifetime = TimeSpan.FromMinutes(30);

    /// <summary>登録の要求の全体の時間の上限（要求の取り消しの代わり。6.2）。</summary>
    private static readonly TimeSpan CreateTimeout = TimeSpan.FromSeconds(60);

    private static AuditTarget LookupTarget(Guid lookupId) => new(AuditTargetType.CareSourcePatientLookup, new AuditTargetId(lookupId));

    private static AuditTarget TargetOf(Guid enrollmentId) => new(AuditTargetType.CareEnrollment, new AuditTargetId(enrollmentId));

    /// <summary>患者の鍵の system が、いまの連携元の構成と同じか（違う鍵は受け付けない。5.1節）。</summary>
    private static bool SameSystem(CareSource source, SourcePatientKey key) =>
        string.Equals(source.Configuration.PatientIdentifierSystem, key.System, StringComparison.Ordinal);

    private static IResult SystemMismatch() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["patientKey"] = ["連携元の患者番号の種類（system）と違います"] });

    private static IResult InvalidNumber() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["patientKey"] = ["患者番号の形が正しくありません"] });

    private static object DisplayBody(SourcePatientDisplay display, DateOnly today) => new
    {
        name = display.Name,
        kana = display.Kana,
        birthDate = display.BirthDate is { } birth ? CareInput.Iso(birth) : null,
        age = display.BirthDate is { } born ? CareDb.Age(born, today) : (int?)null,
        gender = display.Gender,
        patientNumber = display.Number,
    };

    // ---- 登録の前の確かめ（POST /source-patients/lookup） ----

    public static async Task<IResult> LookupAsync(JsonElement body, CareDb care, CareSourceResolver sources, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey");
        var key = CareInput.ReadPatientKey(input);
        if (input.ErrorResult() is not null || key is null)
        {
            return input.ErrorResult()!;
        }

        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        await care.UnitOfWork.RollbackAsync(ct);
        if (source is null)
        {
            await RecordLookupAsync(care, audit, key.Value, SourcePatientLookupResults.NotConfigured, AuditOutcome.Failed);
            return CareInput.NotConfigured();
        }

        if (!SameSystem(source, key.Value))
        {
            await RecordLookupAsync(care, audit, key.Value, CareCodes.Code(SourceState.KeySystemMismatch), AuditOutcome.Failed);
            return SystemMismatch();
        }

        if (!source.Configuration.TryNormalizeKey(key.Value, out var normalized))
        {
            return InvalidNumber();
        }

        SourcePatientLookup lookup;
        try
        {
            lookup = await source.Source.FindPatientAsync(normalized, ct);
        }
        catch (ClinicalSourceReadException)
        {
            // 連携元が読めなかったときも、引こうとしたことを残す（fhir-read-api.md 8.2節）。
            await RecordLookupAsync(care, audit, normalized, SourcePatientLookupResults.SourceUnavailable, AuditOutcome.Failed);
            return CareInput.SourceUnavailable();
        }

        // 登録に使えるのは、読めて（使われていて死亡でない）、生年月日がある患者だけ。使えない患者では似た患者も数えない（care-enrollment.md 6.1）。
        var usable = lookup.State == SourceState.Readable && lookup.Patient?.Display.BirthDate is not null;
        var similar = usable ? await CountSimilarAsync(source.Source, lookup.Patient!.Display, ct) : null;

        await care.UnitOfWork.BeginAsync(ct);
        var enrolled = await care.Db.Enrollments.AsNoTracking()
            .AnyAsync(e => e.Status == Active && e.PatientKeySystem == normalized.System && e.PatientKeyValue == normalized.Value, ct);
        var row = AddLookup(care, audit, normalized, CareCodes.Code(lookup.State), AuditOutcome.Succeeded, similar);
        await care.Db.SaveChangesAsync(ct);
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            lookupId = usable ? row.Id : (Guid?)null,
            patientKey = new { system = normalized.System, value = normalized.Value },
            state = CareCodes.Code(lookup.State),
            stateText = lookup.State == SourceState.Readable ? null : CareReadEndpoints.SourceStateText(CareCodes.Code(lookup.State)),
            exactlyOne = lookup.Patient is not null,
            patient = lookup.Patient is { } p ? DisplayBody(p.Display, care.Today()) : null,
            active = lookup.Patient?.Facts.Active,
            deceased = lookup.Patient?.Facts.Deceased,
            alreadyEnrolled = enrolled,
            similar = similar is null ? null : new { sameKana = similar.SameKana, sameBirthDate = similar.SameBirthDate, sameKanaAndBirthDate = similar.SameKanaAndBirthDate },
            lookupExpiresAt = usable ? row.LookedUpAt + ConfirmationLifetime : (DateTimeOffset?)null,
        });
    }

    /// <summary>似た患者の数（本人を除く。null は「数えられなかった」）。</summary>
    private sealed record SimilarCounts(int? SameKana, int? SameBirthDate, int? SameKanaAndBirthDate);

    /// <summary>
    /// 同じ読み・同じ生年月日・その両方の患者を1回ずつ数える（6.1）。数える読みだけの失敗では確かめ全体を失敗にせず、その数を null にする。
    /// カナのない患者は、カナの2つを数えない（null）。
    /// </summary>
    private static async Task<SimilarCounts> CountSimilarAsync(IClinicalSource source, SourcePatientDisplay patient, CancellationToken ct)
    {
        async Task<int?> CountAsync(string? kana, DateOnly? birthDate)
        {
            try
            {
                return SimilarPatientRules.ExcludingSelf(await source.CountSimilarPatientsAsync(kana, birthDate, ct));
            }
            catch (ClinicalSourceReadException)
            {
                return null;
            }
        }

        var kana = string.IsNullOrWhiteSpace(patient.Kana) ? null : patient.Kana;
        return new SimilarCounts(
            kana is null ? null : await CountAsync(kana, null),
            await CountAsync(null, patient.BirthDate),
            kana is null ? null : await CountAsync(kana, patient.BirthDate));
    }

    /// <summary>
    /// 確かめの記録の行（care.source_patient_lookup）を積み、監査をその行を対象にして同じトランザクションで積む（fhir-read-api.md 3.6・8.2節、#326 の対策1）。
    /// 監査には患者の鍵も似た患者の数も入れない（行を target_id で指すだけ）。
    /// </summary>
    private static SourcePatientLookupRow AddLookup(CareDb care, IAuditRecorder audit, SourcePatientKey key, string result, AuditOutcome outcome, SimilarCounts? similar = null)
    {
        var row = new SourcePatientLookupRow
        {
            Id = Guid.CreateVersion7(), PatientKeySystem = key.System, PatientKeyValue = key.Value, LookedUpBy = care.CurrentStaff, Result = result,
            SameKanaCount = similar?.SameKana, SameBirthDateCount = similar?.SameBirthDate, SameKanaAndBirthDateCount = similar?.SameKanaAndBirthDate,
        };
        care.Db.SourcePatientLookups.Add(row);
        audit.Record(new AuditEvent(AuditAction.CareSourcePatientLookedUp, outcome) { Target = LookupTarget(row.Id) });
        return row;
    }

    /// <summary>
    /// 失敗した確かめの記録を、自分のトランザクションで書く。要求の取り消しで記録を避けられないよう、要求の CancellationToken は渡さない（lessons #85）。
    /// </summary>
    private static async Task RecordLookupAsync(CareDb care, IAuditRecorder audit, SourcePatientKey key, string result, AuditOutcome outcome)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await care.UnitOfWork.BeginAsync(timeout.Token);
        AddLookup(care, audit, key, result, outcome);
        await care.Db.SaveChangesAsync(timeout.Token);
        await care.UnitOfWork.CommitAsync(timeout.Token);
    }

    // ---- 台帳の検索（POST /enrollments/search） ----

    /// <summary>
    /// 患者の台帳の登録（有効・終えたもの）を返す（care-enrollment.md 6.3・11.8）。登録があれば連携元の患者を1回読み、登録ごとの本人の照らしの結果だけを返す。
    /// 登録のときの生年月日も、連携元の患者の表示も返さない（別の人の値でありうる。care-followup.md 5.3、HZ-313）。
    /// </summary>
    public static async Task<IResult> SearchAsync(
        JsonElement body, CareDb care, CareSourceResolver sources, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey");
        var received = CareInput.ReadPatientKey(input);
        if (input.ErrorResult() is not null || received is null)
        {
            return input.ErrorResult()!;
        }

        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        var key = received.Value;
        if (source is not null && SameSystem(source, key) && !source.Configuration.TryNormalizeKey(key, out key))
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return InvalidNumber();
        }

        var any = await care.Db.Enrollments.AsNoTracking().AnyAsync(e => e.PatientKeySystem == key.System && e.PatientKeyValue == key.Value, ct);
        await care.UnitOfWork.RollbackAsync(ct);

        // 連携元の読みは DB のトランザクションの外で済ませる。読めなくても登録は返し、照らしの結果を null（確かめられなかった）にする。
        SourcePatientLookup? lookup = null;
        if (any && source is not null)
        {
            try
            {
                lookup = await source.Source.FindPatientAsync(key, ct);
            }
            catch (ClinicalSourceReadException)
            {
                lookup = null;
            }
        }

        await care.UnitOfWork.BeginAsync(ct);
        var rows = await care.Db.Enrollments.AsNoTracking()
            .Where(e => e.PatientKeySystem == key.System && e.PatientKeyValue == key.Value)
            .OrderByDescending(e => e.StartedAt).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var sinceRuns = rows.Select(r => r.SourceStateSinceRunId).OfType<Guid>().ToList();
        var sinceDates = await care.Db.ExtractionRuns.AsNoTracking().Where(r => sinceRuns.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.AsOfDate, ct);
        var open = CareCodes.Code(CareTaskStatus.Open);

        // 開いた作業は、台帳の要確認の欄（K1）と同じく患者の鍵で引く（前の登録に付いたままの作業も見せる）。
        var openTasks = rows.Count == 0 ? [] : await care.Db.Tasks.AsNoTracking()
            .Where(t => t.Status == open && t.PatientKeySystem == key.System && t.PatientKeyValue == key.Value)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).Select(t => new { taskId = t.Id, kind = t.Kind }).ToListAsync(ct);
        var changes = (await care.Db.EnrollmentPrimaryStaffChanges.AsNoTracking().Where(c => ids.Contains(c.EnrollmentId)).ToListAsync(ct)).ToLookup(c => c.EnrollmentId);
        var primaries = rows.Select(r => r.PrimaryStaffId).OfType<StaffId>().Distinct().ToList();
        var primaryStates = await staff.GetStaffOperationStatesAsync(primaries, Operation.CareTaskHandle, ct);
        var now = care.Now();
        var primaryRoles = (await staff.GetRolesAtAsync(primaries.Select(p => (p, now)).ToList(), ct)).Zip(primaries).ToDictionary(x => x.Second, x => x.First);
        var names = await staff.GetDisplayNamesAsync(
            rows.SelectMany(r => new[] { r.StartedBy, r.EndedBy, r.PrimaryStaffId })
                .Concat(changes.SelectMany(g => g).SelectMany(c => new[] { c.FromStaffId, c.ToStaffId, c.ChangedBy }))
                .OfType<StaffId>().Distinct().ToList(), ct);
        object? Person(StaffId? id) => id is { } s ? new { staffId = s.Value, displayName = names.GetValueOrDefault(s) } : null;

        if (rows.Count == 0)
        {
            audit.Record(new AuditEvent(AuditAction.CareEnrollmentsSearched, AuditOutcome.Succeeded));
        }

        foreach (var row in rows)
        {
            // 誰の情報を見たかを、返した登録ごとに残す（患者の鍵は台帳の行からたどる。care-enrollment.md 6.3、REQ-810 の2）。
            audit.Record(new AuditEvent(AuditAction.CareEnrollmentsSearched, AuditOutcome.Succeeded) { Target = TargetOf(row.Id) });
        }

        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(r =>
            {
                var current = lookup is null ? (SourceState?)null
                    : lookup.Patient is { } patient ? IdentityRules.Check(lookup.State, r.IdentityBirthDate, patient.Display.BirthDate) : lookup.State;

                // 終えたときのメモは自由文で患者の事情が入りうるので、同じ患者だと確かめられたときだけ返す。
                var samePerson = current is SourceState.Readable or SourceState.Inactive or SourceState.Deceased;
                return new
                {
                    enrollmentId = r.Id,
                    version = r.Version,
                    program = r.Program,
                    status = r.Status,
                    primaryStaffId = r.PrimaryStaffId?.Value,
                    primaryStaff = r.PrimaryStaffId is { } p
                        ? new { staffId = p.Value, displayName = names.GetValueOrDefault(p), roles = primaryRoles[p], valid = primaryStates.GetValueOrDefault(p) }
                        : null,
                    startedAt = r.StartedAt,
                    startedBy = Person(r.StartedBy),
                    endedAt = r.EndedAt,
                    endedBy = Person(r.EndedBy),
                    endReason = r.EndReason,
                    endNote = samePerson ? r.EndNote : null,
                    endNoteWithheld = !samePerson && r.EndNote is not null,
                    currentSourceState = current is { } c ? CareCodes.Code(c) : null,
                    currentSourceStateText = current is { } ct1 && ct1 != SourceState.Readable ? CareReadEndpoints.SourceStateText(CareCodes.Code(ct1)) : null,
                    lastSourceState = r.LastSourceState,
                    lastSourceStateText = r.LastSourceState is { } last && last != CareCodes.Code(SourceState.Readable) ? CareReadEndpoints.SourceStateText(last) : null,
                    sourceStateSince = r.SourceStateSinceRunId is { } run && sinceDates.TryGetValue(run, out var date) ? CareInput.Iso(date) : null,
                    openTasks,
                    primaryStaffChanges = changes[r.Id].OrderBy(x => x.EnrollmentVersion).Select(x => new
                    {
                        enrollmentVersion = x.EnrollmentVersion,
                        from = Person(x.FromStaffId),
                        to = Person(x.ToStaffId),
                        changedAt = x.ChangedAt,
                        changedBy = Person(x.ChangedBy),
                    }).ToList(),
                };
            }).ToList(),
        });
    }

    // ---- 登録（POST /enrollments） ----

    /// <summary>登録の要求のうち、確かめた後の値（形の確かめを通ったもの）。</summary>
    private sealed record CreateRequest(
        Guid LookupId, SourcePatientKey Key, string? Name, string? Kana, DateOnly BirthDate, string? Gender, bool SimilarAcknowledged, string Program, StaffId? PrimaryStaff);

    /// <summary>
    /// 登録（care-enrollment.md 6.2。手順の番号は設計メモの番号）。どれで止まっても台帳には何も書かない。
    /// 送ってすぐ接続を切っても、拒んだ記録を避けられず、途中で止まった形も残らないよう、要求の取り消しでなく自分の時間の上限で動かす。
    /// </summary>
    public static async Task<IResult> CreateAsync(JsonElement body, CareDb care, CareSourceResolver sources, IStaffDirectory staff, IAuditRecorder audit)
    {
        // 1. 本文の形・連携元の構成・番号の種類
        var input = RequestBody.Read(body, "lookupId", "patientKey", "confirmedName", "confirmedKana", "confirmedBirthDate", "confirmedGender", "similarAcknowledged", "program", "primaryStaffId");
        var lookupId = CareInput.ReadGuid(input, "lookupId", "患者の確かめ（lookupId）を指定してください");
        var received = CareInput.ReadPatientKey(input);
        var name = ReadConfirmed(input, "confirmedName");
        var kana = ReadConfirmed(input, "confirmedKana");
        var birthDate = CareInput.ReadDate(input, "confirmedBirthDate", "確かめた生年月日（yyyy-MM-dd）を指定してください");
        var gender = ReadConfirmed(input, "confirmedGender");
        var acknowledged = input.Bool("similarAcknowledged", "似た患者を確かめたか（similarAcknowledged）は真偽値で指定してください");
        var program = CareInput.ReadCode<CareProgram>(input, "program", "管理の種類を選んでください");
        var primary = CareInput.ReadGuid(input, "primaryStaffId", "主担当の職員の指定が正しくありません", required: false);
        if (input.ErrorResult() is not null || received is null)
        {
            return input.ErrorResult()!;
        }

        using var timeout = new CancellationTokenSource(CreateTimeout);
        var ct = timeout.Token;
        await care.UnitOfWork.BeginAsync(ct);
        var source = await sources.CurrentAsync(ct);
        await care.UnitOfWork.RollbackAsync(ct);
        if (source is null)
        {
            return CareInput.NotConfigured();
        }

        if (!SameSystem(source, received.Value))
        {
            return SystemMismatch();
        }

        if (!source.Configuration.TryNormalizeKey(received.Value, out var key))
        {
            return InvalidNumber();
        }

        var request = new CreateRequest(
            lookupId!.Value, key, name, kana, birthDate!.Value, gender, acknowledged, CareCodes.Code(program!.Value), primary is { } chosen ? new StaffId(chosen) : null);

        // 2. いまの医療機関の、この職員の確かめか（ない・別の職員・別の医療機関は、区別せずに答える）
        await care.UnitOfWork.BeginAsync(ct);
        var me = care.CurrentStaff;
        var confirmation = await care.Db.SourcePatientLookups.AsNoTracking().SingleOrDefaultAsync(l => l.Id == request.LookupId && l.LookedUpBy == me, ct);
        if (confirmation is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return ConfirmationRequired();
        }

        // 3. 送り直しか（状態の確かめより先に見る。終えた後に古い要求が届いても、登録は復活しない）
        if (await ResentAsync(care, audit, request, ct) is { } resent)
        {
            return resent;
        }

        // 4. 確かめた患者と同じ患者か
        if (!string.Equals(confirmation.PatientKeySystem, key.System, StringComparison.Ordinal) || !string.Equals(confirmation.PatientKeyValue, key.Value, StringComparison.Ordinal))
        {
            await CareInput.RecordPatientMismatchAsync(audit, LookupTarget(request.LookupId));
            return CareInput.PatientMismatch();
        }

        // ここから先（5〜9）で拒むときは、返す前に3をもう一度確かめる：同じ確かめの先の要求が、その間に登録を済ませていることがあるため。
        async Task<IResult> RefuseAsync(IResult refusal, bool patientDiffers = false)
        {
            if (await ResentAsync(care, audit, request, ct) is { } finished)
            {
                return finished;
            }

            if (patientDiffers)
            {
                await CareInput.RecordPatientMismatchAsync(audit, LookupTarget(request.LookupId));
            }

            return refusal;
        }

        // 5. 登録に使える確かめで、期限の内か（行の時刻と同じ DB の時計で比べる）
        if (confirmation.Result != CareCodes.Code(SourceState.Readable))
        {
            return await RefuseAsync(ConfirmationRequired());
        }

        await care.UnitOfWork.BeginAsync(ct);
        var databaseNow = await care.Db.Database.SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"").SingleAsync(ct);
        var primaryValid = request.PrimaryStaff is not { } ps || await staff.CanStaffPerformAsync(ps, Operation.CareTaskHandle, ct);
        await care.UnitOfWork.RollbackAsync(ct);
        if (databaseNow > confirmation.LookedUpAt + ConfirmationLifetime)
        {
            return await RefuseAsync(CareInput.Problem(StatusCodes.Status409Conflict, "confirmation-expired", "患者を確かめてから時間がたっています。もう一度確かめてください（登録していません）"));
        }

        // 6. 似た患者がいる・数えられなかったなら、職員が確かめたか（HZ-215）
        if (!request.SimilarAcknowledged && SimilarPatientRules.NeedsAcknowledgement(confirmation.SameKanaCount, confirmation.SameBirthDateCount, confirmation.SameKanaAndBirthDateCount))
        {
            return await RefuseAsync(CareInput.Problem(StatusCodes.Status422UnprocessableEntity, "similar-not-acknowledged", "似た患者を確かめたことが示されていません（登録していません）"));
        }

        // 7. 主担当が作業を扱える職員か
        if (!primaryValid)
        {
            return await RefuseAsync(CareInput.InvalidAssignee());
        }

        // 8. 連携元を引き直し、見た5項目（患者番号は鍵）と同じか。違っても、今の値は返さない。
        SourcePatientLookup lookup;
        try
        {
            lookup = await source.Source.FindPatientAsync(key, ct);
        }
        catch (ClinicalSourceReadException)
        {
            return await RefuseAsync(CareInput.SourceUnavailable());
        }

        if (lookup.State != SourceState.Readable || lookup.Patient?.Display is not { } display || display.BirthDate != request.BirthDate
            || !string.Equals(display.Name, request.Name, StringComparison.Ordinal) || !string.Equals(display.Kana, request.Kana, StringComparison.Ordinal)
            || !string.Equals(display.Gender, request.Gender, StringComparison.Ordinal))
        {
            return await RefuseAsync(
                CareInput.Problem(StatusCodes.Status409Conflict, "patient-confirmation-mismatch", "連携元の患者と、確かめた内容が一致しません。もう一度確かめてください（登録していません）"),
                patientDiffers: true);
        }

        // 9. 登録・主担当の版1の行・監査を同じトランザクションで書く。有効な登録があるかは先に読まず、一意の索引で止める
        // （先に読むと、先の要求が済んだ直後の送り直しに、自分の登録なのに already-enrolled を返す）。
        await care.UnitOfWork.BeginAsync(ct);
        var row = new EnrollmentRow
        {
            Id = Guid.CreateVersion7(), PatientKeySystem = key.System, PatientKeyValue = key.Value, Program = request.Program, Status = Active,
            PrimaryStaffId = request.PrimaryStaff, StartedAt = care.Now(), StartedBy = me, Version = 1, ConfirmedLookupId = request.LookupId,

            // 本人の照らしの値（care-followup.md 5.2・6.7節）。上で連携元の生年月日と一致を確かめた値。以後、連携元を読むたびにこれと比べる。
            IdentityBirthDate = request.BirthDate,
        };
        care.Db.Enrollments.Add(row);
        care.Db.EnrollmentPrimaryStaffChanges.Add(PrimaryStaffChange(care, row.Id, 1, null, request.PrimaryStaff, row.StartedAt));
        audit.Record(new AuditEvent(AuditAction.CareEnrollmentCreated, AuditOutcome.Succeeded) { Target = TargetOf(row.Id) });
        try
        {
            await care.Db.SaveChangesAsync(ct);
            await care.UnitOfWork.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // 取り消した後に変更の追跡も捨てる（残すと、次の確かめのトランザクションで同じ行をまた書こうとする）。
            await care.UnitOfWork.RollbackAsync(ct);
            care.Db.ChangeTracker.Clear();
            return await RefuseAsync(CareInput.Problem(StatusCodes.Status409Conflict, "already-enrolled", "この患者は、すでに台帳に登録されています"));
        }

        return Results.Json(
            new { enrollmentId = row.Id, version = row.Version, status = row.Status, patient = DisplayBody(display, care.Today()) }, statusCode: StatusCodes.Status201Created);
    }

    private static IResult ConfirmationRequired() =>
        CareInput.Problem(StatusCodes.Status409Conflict, "confirmation-required", "この患者の確かめが見つかりません。もう一度確かめてください（登録していません）");

    /// <summary>確かめの画面に出した値（表示がなかったら null）。キーを省いたら誤り：見せていないことに気づかずに登録しないため。</summary>
    private static string? ReadConfirmed(RequestBody input, string name)
    {
        const string Message = "確かめた値を指定してください（表示がなかったら null）";
        if (!input.HasKey(name))
        {
            input.Errors[name] = [Message];
            return null;
        }

        return input.String(name, Message);
    }

    /// <summary>
    /// この確かめで作った登録がすでにあるか（手順3）。なければ null。同じ内容の送り直しなら 200（患者の情報は返さない）、違えば 409。
    /// 比べる主担当は、いまの値でなく登録のとき（履歴の版1の行）。開いているトランザクションは閉じて返す。
    /// </summary>
    private static async Task<IResult?> ResentAsync(CareDb care, IAuditRecorder audit, CreateRequest request, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        var existing = await care.Db.Enrollments.AsNoTracking().SingleOrDefaultAsync(e => e.ConfirmedLookupId == request.LookupId, ct);
        var first = existing is null ? null
            : await care.Db.EnrollmentPrimaryStaffChanges.AsNoTracking().SingleOrDefaultAsync(c => c.EnrollmentId == existing.Id && c.EnrollmentVersion == 1, ct);
        await care.UnitOfWork.RollbackAsync(ct);
        if (existing is null)
        {
            return null;
        }

        var samePatient = string.Equals(existing.PatientKeySystem, request.Key.System, StringComparison.Ordinal)
                          && string.Equals(existing.PatientKeyValue, request.Key.Value, StringComparison.Ordinal);
        if (samePatient && string.Equals(existing.Program, request.Program, StringComparison.Ordinal) && first is not null && first.ToStaffId == request.PrimaryStaff)
        {
            return Results.Ok(new { enrollmentId = existing.Id, version = existing.Version, status = existing.Status });
        }

        if (!samePatient)
        {
            await CareInput.RecordPatientMismatchAsync(audit, LookupTarget(request.LookupId));
        }

        return CareInput.Problem(StatusCodes.Status409Conflict, "confirmation-already-used", "この確かめは、もう登録に使われています。もう一度確かめてください（登録していません）");
    }

    /// <summary>台帳の登録への書き込みの前の共通の確かめ。成功なら、トランザクションを開いたまま、ロックした登録の行を返す。</summary>
    private static async Task<(EnrollmentRow? Row, IResult? Error)> PrepareAsync(
        CareDb care, IAuditRecorder audit, Guid enrollmentId, RequestBody input, SourcePatientKey? key, int? expectedVersion, CancellationToken ct)
    {
        await care.UnitOfWork.BeginAsync(ct);
        await care.LockEnrollmentAsync(enrollmentId, ct);
        var row = await care.Db.Enrollments.AsNoTracking().SingleOrDefaultAsync(e => e.Id == enrollmentId, ct);
        if (row is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return (null, CareInput.NotFound());
        }

        if (input.ErrorResult() is not null || key is null)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return (null, input.ErrorResult() ?? Results.ValidationProblem(input.Errors));
        }

        if (!string.Equals(row.PatientKeySystem, key.Value.System, StringComparison.Ordinal) || !string.Equals(row.PatientKeyValue, key.Value.Value, StringComparison.Ordinal))
        {
            await CareInput.RecordPatientMismatchAsync(audit, TargetOf(row.Id));
            return (null, CareInput.PatientMismatch());
        }

        if (row.Status != Active)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return (null, CareInput.Problem(StatusCodes.Status409Conflict, "enrollment-ended", "この台帳の登録はもう終わっています"));
        }

        if (expectedVersion != row.Version)
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return (null, CareInput.VersionConflict());
        }

        return (row, null);
    }

    // ---- 主担当（POST /enrollments/{enrollmentId}/primary-staff） ----

    public static async Task<IResult> PrimaryStaffAsync(Guid enrollmentId, JsonElement body, CareDb care, IStaffDirectory staff, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "expectedVersion", "staffId");
        var key = CareInput.ReadPatientKey(input);
        var version = CareInput.ReadInt(input, "expectedVersion", "読んだときの版（expectedVersion）を指定してください");
        var staffId = CareInput.ReadGuid(input, "staffId", "主担当の職員の指定が正しくありません", required: false);
        var (row, error) = await PrepareAsync(care, audit, enrollmentId, input, key, version, ct);
        if (row is null)
        {
            return error!;
        }

        var primary = staffId is { } s ? new StaffId(s) : (StaffId?)null;
        if (primary == row.PrimaryStaffId)
        {
            // 変わらない変更は、版も履歴も増やさない（care-enrollment.md 8.3）。
            await care.UnitOfWork.RollbackAsync(ct);
            return Results.Ok(new { enrollmentId, version = row.Version, primaryStaffId = primary?.Value });
        }

        if (primary is { } p && !await staff.CanStaffPerformAsync(p, Operation.CareTaskHandle, ct))
        {
            await care.UnitOfWork.RollbackAsync(ct);
            return CareInput.InvalidAssignee();
        }

        var primaryValue = primary?.Value;
        await care.ExecuteAsync($"""
            UPDATE care.enrollment SET primary_staff_id = {primaryValue}, version = version + 1
            WHERE tenant_id = {care.Tenant} AND id = {enrollmentId} AND status = 'active' AND version = {row.Version}
            """, ct);
        care.Db.EnrollmentPrimaryStaffChanges.Add(PrimaryStaffChange(care, enrollmentId, row.Version + 1, row.PrimaryStaffId, primary, care.Now()));
        await care.Db.SaveChangesAsync(ct);
        audit.Record(new AuditEvent(AuditAction.CareEnrollmentPrimaryStaffChanged, AuditOutcome.Succeeded) { Target = TargetOf(enrollmentId) });
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { enrollmentId, version = row.Version + 1, primaryStaffId = primaryValue });
    }

    /// <summary>主担当の履歴の1行（追記だけ。care-enrollment.md 8.3）。台帳の行のロックの下（登録のときは同じトランザクション）で書く。</summary>
    private static EnrollmentPrimaryStaffChangeRow PrimaryStaffChange(CareDb care, Guid enrollmentId, int version, StaffId? from, StaffId? to, DateTimeOffset at) => new()
    {
        Id = Guid.CreateVersion7(), EnrollmentId = enrollmentId, EnrollmentVersion = version, FromStaffId = from, ToStaffId = to, ChangedAt = at, ChangedBy = care.CurrentStaff,
    };

    // ---- 終える（POST /enrollments/{enrollmentId}/end） ----

    public static async Task<IResult> EndAsync(Guid enrollmentId, JsonElement body, CareDb care, IAuditRecorder audit, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientKey", "expectedVersion", "reason", "note");
        var key = CareInput.ReadPatientKey(input);
        var version = CareInput.ReadInt(input, "expectedVersion", "読んだときの版（expectedVersion）を指定してください");
        var reason = CareInput.ReadCode<EnrollmentEndReason>(input, "reason", "終える理由を選んでください");
        var note = CareInput.ReadNote(input, "note", required: reason == EnrollmentEndReason.Other); // 理由が「その他」ならメモ必須（6.7節）
        var (row, error) = await PrepareAsync(care, audit, enrollmentId, input, key, version, ct);
        if (row is null)
        {
            return error!;
        }

        var reasonCode = CareCodes.Code(reason!.Value);
        await care.ExecuteAsync($"""
            UPDATE care.enrollment SET status = 'ended', ended_at = {care.Now()}, ended_by = {care.CurrentStaff.Value}, end_reason = {reasonCode}, end_note = {note},
                   version = version + 1
            WHERE tenant_id = {care.Tenant} AND id = {enrollmentId} AND status = 'active' AND version = {row.Version}
            """, ct);
        audit.Record(new AuditEvent(AuditAction.CareEnrollmentEnded, AuditOutcome.Succeeded) { Target = TargetOf(enrollmentId) });
        await care.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new { enrollmentId, version = row.Version + 1, status = "ended", reason = reasonCode });
    }
}
