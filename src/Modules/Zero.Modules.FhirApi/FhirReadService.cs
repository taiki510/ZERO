using System.Data.Common;
using System.Diagnostics;
using Resource = Hl7.Fhir.Model.Resource;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Zero.Contracts.FhirRead;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Orders;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.FhirApi;

/// <summary>
/// 読みの処理（docs/specs/fhir-read-api.md 4.2・4.3・7・8.1節）と読みの束（docs/specs/fhir-read-batch.md 5・6・7節、ADR-0034）。
/// クライアントを引数に取り、ほかのモジュールからは呼べない（internal）。
/// 同じプロセスの呼び出しは <see cref="ZeroCareSupportReadPort"/>（内蔵のクライアントに結び付いた IFhirReadPort）から来る。
/// HTTP の受け口（M6）を足すときは、トークンから決めたクライアントでこのメソッドを直接呼ぶ（7.3節）。
/// 医療機関と職員は、呼んだ側の要求のスコープ（<see cref="ITenantContext"/>・<see cref="ICurrentUser"/>）から読み、要求の値からは決めない。
/// 読みは新しいサービスのスコープ（自分の接続とトランザクション）で行う。呼んだ側のトランザクションと混ざらない（4.3節の2）。
/// 1件の読みと束は、同じ処理（<see cref="ExecuteAsync"/>）を通る。1件の読みは「entry が1つの束」として処理し、判断（引数の解釈・認可・変換・監査の種類と患者の欄）を
/// 書き分けない（同値の約束。fhir-read-batch.md 6.1節）。違うのは、機能の宣言（metadata）を 1件の読みだけが返すことと、応答の包み方とログの行だけ。
/// </summary>
internal sealed partial class FhirReadService(IServiceScopeFactory scopes, ITenantContext tenant, ICurrentUser user, ILogger<FhirReadService> logger)
{
    /// <summary>1回の検索の結果の上限（5.1節）。超えれば切り詰めずに 422。</summary>
    internal const int MaxResults = 500;

    /// <summary>1つの束の entry の数の上限（fhir-read-batch.md 5.4節）。超えれば切り詰めずに束全体を 422。</summary>
    internal const int MaxBatchEntries = 200;

    /// <summary>1回の読み（束なら束の1回）の時間の上限（4.3節の5）。拒否の記録の時間の上限も同じ値。</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private const string LoginMessage = "ログインした職員の要求のスコープから呼んでください。";
    private const string TransientMessage = "いま読めません。時間をおいて読み直してください。";

    /// <summary>entry ごとの結果。200 のときは本文のリソース、そうでないときは OperationOutcome。</summary>
    private sealed record EntryResult(int Status, Resource Body, int Count);

    public async Task<FhirReadResponse> ReadAsync(FhirClient client, FhirReadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);

        // 7.1 の1：医療機関（と職員）。どちらかがなければ何も読まない。職員のいない呼び出し（夜間の自動の抽出など）は受け付けない（13節）。
        if (tenant.Current is not { } currentTenant || user.StaffId is not { } staff || user.UserId is null)
        {
            return Single(request, Failure(401, "login", LoginMessage));
        }

        // 機能の宣言は1件の読みだけで返す（束の entry には入れない。fhir-read-batch.md 5.3節）。
        if (FhirQueryParser.Route(request).Query is { Kind: FhirQueryKind.Metadata } metadata)
        {
            return metadata.Error is { } metadataError
                ? Single(request, Failure(400, "invalid", metadataError))
                : Single(request, new EntryResult(200, FhirConversion.Capability(), 0));
        }

        var results = await ExecuteAsync(client, [request], batch: false, currentTenant, staff, cancellationToken);
        return Single(request, results?[0] ?? Failure(503, "transient", TransientMessage));
    }

    /// <summary>
    /// 読みの束（fhir-read-batch.md 5.1・5.4・6.3節）。entries の i 番目の結果が、応答の Bundle（batch-response）の entry の i 番目に入る。
    /// 束そのものを処理できないとき（医療機関・職員がない、entry が 0個・上限を超える、時間切れ・DB の失敗・監査が書けない）は、束全体の状態コードと
    /// OperationOutcome を返し、entry ごとの結果は返さない（切り詰めない・一部だけを返さない）。
    /// </summary>
    public async Task<FhirReadResponse> ReadBatchAsync(FhirClient client, IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Any(e => e is null))
        {
            throw new ArgumentException("束の entry に null があります。", nameof(entries));
        }

        var started = Stopwatch.GetTimestamp();

        // 6.3 の1：医療機関と職員（束全体）。
        if (tenant.Current is not { } currentTenant || user.StaffId is not { } staff || user.UserId is null)
        {
            return BatchFailure(entries, started, 401, "login", LoginMessage);
        }

        // 6.3 の2：束の形。
        if (entries.Count == 0)
        {
            return BatchFailure(entries, started, 400, "invalid", "束に entry がありません。");
        }

        if (entries.Count > MaxBatchEntries)
        {
            return BatchFailure(entries, started, 422, "too-costly", $"束の entry が {MaxBatchEntries} 個を超えます。束を分けてください（切り詰めて読むことはしません）。");
        }

        var results = await ExecuteAsync(client, entries, batch: true, currentTenant, staff, cancellationToken);
        if (results is null)
        {
            return BatchFailure(entries, started, 503, "transient", TransientMessage);
        }

        WriteBatchLog(entries, StatusSummary(results), 200, started);
        return new FhirReadResponse(200, FhirConversion.Serialize(FhirConversion.BatchResponse(results.Select(r => (r.Status, r.Body)).ToList())));
    }

    /// <summary>
    /// 1件の読みと束の共通の処理（fhir-read-batch.md 6.3節の3〜8）。entry ごとの結果を要求の並びで返す。
    /// 時間切れ・DB の失敗・監査が書けないときは null（呼ぶ側が 503 にする。成功の監査は残らない。ADR-0012）。呼んだ側の取り消しには従う（例外）。
    /// </summary>
    private async Task<EntryResult[]?> ExecuteAsync(
        FhirClient client, IReadOnlyList<FhirReadRequest> requests, bool batch, TenantId currentTenant, StaffId staff, CancellationToken cancellationToken)
    {
        var results = new EntryResult?[requests.Count];
        var queries = new FhirQuery?[requests.Count];

        // 6.3 の3：entry ごとの振り分け（404・405。記録しない）。機能の宣言は束の entry にできない（400。記録しない）。
        for (var i = 0; i < requests.Count; i++)
        {
            var routing = FhirQueryParser.Route(requests[i]);
            if (routing.Query is not { } query)
            {
                results[i] = Failure(routing.Status!.Value, routing.IssueCode!, routing.Message!);
            }
            else if (query.Kind == FhirQueryKind.Metadata)
            {
                results[i] = Failure(400, "invalid", "機能の宣言（metadata）は束の entry にできません。");
            }
            else if (batch && query.Kind == FhirQueryKind.PatientCount)
            {
                // 束は「患者ごとの読みを並べたもの」。患者を1人に絞らない件数の検索は、1件の読みだけで受ける（care-enrollment.md 5節、ADR-0062）。
                results[i] = Failure(400, "invalid", "件数だけの患者の検索は束の entry にできません。");
            }
            else
            {
                queries[i] = query;
            }
        }

        if (queries.All(q => q is null))
        {
            return Complete(results);
        }

        // 権限の確かめと拒否の記録は、呼んだ側の取り消しで避けられないよう、時間の上限だけの取り消しで行う（7.1 の3。lessons #85）。
        using var authorizationTimeout = new CancellationTokenSource(Timeout);
        var authorizationToken = authorizationTimeout.Token;
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readTimeout.CancelAfter(Timeout);
        var readToken = readTimeout.Token;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await services.GetRequiredService<ITenantContext>().SetAsync(currentTenant, authorizationToken);
            var unitOfWork = services.GetRequiredService<IUnitOfWork>();

            // 6.3 の4：操作した職員が、クライアントに結び付けた操作のどれかを持つか（束で1回。同じ職員・同じクライアントなので entry ごとに変わらない）。
            // 6.3 の5：entry ごとにクライアントの範囲（7.1 の2）。
            var staffMayRead = await StaffMayReadAsync(services, client, staff, authorizationToken);
            var denied = new List<int>();
            for (var i = 0; i < queries.Length; i++)
            {
                if (queries[i] is { } query && !(staffMayRead && client.Allows(query.ResourceType, query.Interaction)))
                {
                    denied.Add(i);
                }
            }

            // 6.3 の6：拒んだ entry の拒否の記録を、読みより先に、別のトランザクションでコミットする。
            if (denied.Count > 0)
            {
                try
                {
                    await RecordDenialsAsync(services, unitOfWork, denied.Select(i => queries[i]!).ToList(), authorizationToken);
                }
                catch (Exception ex) when (ex is DbException or DbUpdateException or CommitOutcomeUnknownException or TimeoutException
                                           || (ex is OperationCanceledException && authorizationTimeout.IsCancellationRequested))
                {
                    // 拒むこと自体は変えない（403 のまま。OperationDenialRecorder と同じ扱い）。記録に失敗したことだけをログに残す。
                    await unitOfWork.RollbackAsync(CancellationToken.None);
                    LogDenialRecordFailed(logger, denied.Count);
                }

                foreach (var i in denied)
                {
                    results[i] = Failure(403, "forbidden", "この読みは許されていません。");
                    queries[i] = null;
                }
            }

            // 6.3 の7：entry ごとの引数の確かめ（400。記録しない）。
            for (var i = 0; i < queries.Length; i++)
            {
                if (queries[i] is { Error: { } error })
                {
                    results[i] = Failure(400, "invalid", error);
                    queries[i] = null;
                }
            }

            if (queries.All(q => q is null))
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                return Complete(results);
            }

            // 6.3 の8：残った entry を読む。
            cancellationToken.ThrowIfCancellationRequested(); // 呼んだ側が取り消していれば、読みは返さない
            await ReadCoreAsync(services, unitOfWork, queries, results, readToken);
            return Complete(results);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // 呼んだ側の取り消しには従う（読みは返さない）
        }
        catch (Exception ex) when (ex is OperationCanceledException or DbException or DbUpdateException or CommitOutcomeUnknownException or TimeoutException)
        {
            // 時間切れ・DB の失敗・監査が書けない（ADR-0012：監査が書けなければ読みも返さない）。
            return null;
        }
    }

    private static async Task<bool> StaffMayReadAsync(IServiceProvider services, FhirClient client, StaffId staff, CancellationToken cancellationToken)
    {
        var directory = services.GetRequiredService<IStaffDirectory>();
        foreach (var operation in client.RequiredStaffOperations)
        {
            if (await directory.CanStaffPerformAsync(staff, operation, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 拒否の記録（access.authorization_denial）と監査（fhir.* の denied）を、拒んだ entry ごとに1件ずつ、1つのトランザクションで書く。
    /// 患者の欄は、要求の患者がいまの医療機関にいるときだけ入れる（ほかの医療機関の患者の有無を記録の差で見せない。8.1節）。番号の検索で拒んだときは番号を引かない（患者の欄なし）。
    /// </summary>
    private static async System.Threading.Tasks.Task RecordDenialsAsync(IServiceProvider services, IUnitOfWork unitOfWork, IReadOnlyList<FhirQuery> denied, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var requested = denied.Select(q => q.Patient).OfType<PatientId>().Distinct().ToList();
        var existing = requested.Count == 0
            ? new HashSet<PatientId>()
            : await services.GetRequiredService<IStandardApiPatientReads>().ExistingAsync(requested, cancellationToken);
        var denialLog = services.GetRequiredService<IAuthorizationDenialLog>();
        var audit = services.GetRequiredService<IAuditRecorder>();
        foreach (var query in denied)
        {
            var action = AuditActionOf(query.Kind);
            PatientId? patient = query.Patient is { } p && existing.Contains(p) ? p : null;
            await denialLog.RecordAsync(action.Code, cancellationToken);
            audit.Record(new AuditEvent(action, AuditOutcome.Denied) { Patient = patient });
        }

        await unitOfWork.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// 許した entry を、1つのトランザクションで、種類ごと（予定・受診・検査は範囲ごと）にまとめて読む（fhir-read-batch.md 6.2節）。
    /// 成功・失敗の監査は、読んだ後・コミットの直前に、entry の並びの順でまとめて積む（7節。ADR-0012 決定1）。監査が書けなければ例外で、何も返さない。
    /// </summary>
    private static async System.Threading.Tasks.Task ReadCoreAsync(IServiceProvider services, IUnitOfWork unitOfWork, FhirQuery?[] queries, EntryResult?[] results, CancellationToken ct)
    {
        var patients = services.GetRequiredService<IStandardApiPatientReads>();
        var audits = new AuditEvent?[queries.Length];
        await unitOfWork.BeginAsync(ct);

        // 患者番号の検索（検査用の数字が合わない番号は渡さず 0件）。
        var numbers = queries.Where(q => q is { Kind: FhirQueryKind.PatientByNumber, Number: not null }).Select(q => q!.Number!.Value).Distinct().ToList();
        var byNumber = numbers.Count == 0 ? new Dictionary<PatientNumber, PatientStandardIdentity>() : await patients.FindIdentitiesByNumbersAsync(numbers, ct);

        // 患者の1件の読み（ない・別の医療機関は 404。記録しない）。
        var readIds = queries.Where(q => q is { Kind: FhirQueryKind.PatientRead }).Select(q => q!.Patient!.Value).Distinct().ToList();
        var byId = readIds.Count == 0 ? new Dictionary<PatientId, PatientStandardIdentity>() : await patients.GetIdentitiesAsync(readIds, ct);

        // 予定・受診・検査の検索：患者のいる・いないを決め、いる患者を範囲（from・to の組）ごとに読む。最も広い範囲でまとめて読まない（6.2節・H11）。
        var scopedIds = queries.Where(q => q is
        {
            Kind: FhirQueryKind.AppointmentSearch or FhirQueryKind.EncounterSearch or FhirQueryKind.ServiceRequestSearch or FhirQueryKind.DiagnosticReportSearch
                or FhirQueryKind.FollowUpRequestSearch,
        }).Select(q => q!.Patient!.Value).Distinct().ToList();
        var existing = scopedIds.Count == 0 ? new HashSet<PatientId>() : await patients.ExistingAsync(scopedIds, ct);
        var appointments = new Dictionary<(DateOnly? From, DateOnly? To), IReadOnlyDictionary<PatientId, IReadOnlyList<AppointmentSnapshot>>>();
        var encounters = new Dictionary<(DateOnly? From, DateOnly? To), IReadOnlyDictionary<PatientId, IReadOnlyList<EncounterSummary>>>();
        foreach (var group in queries.Where(q => q is { Kind: FhirQueryKind.AppointmentSearch } && existing.Contains(q.Patient!.Value)).GroupBy(q => (q!.From, q.To)))
        {
            appointments[group.Key] = await services.GetRequiredService<IStandardApiAppointmentReads>()
                .ListForPatientsAsync(group.Select(q => q!.Patient!.Value).Distinct().ToList(), group.Key.From, group.Key.To, MaxResults + 1, ct);
        }

        foreach (var group in queries.Where(q => q is { Kind: FhirQueryKind.EncounterSearch } && existing.Contains(q.Patient!.Value)).GroupBy(q => (q!.From, q.To)))
        {
            encounters[group.Key] = await services.GetRequiredService<IStandardApiEncounterReads>()
                .ListForPatientsAsync(group.Select(q => q!.Patient!.Value).Distinct().ToList(), group.Key.From, group.Key.To, MaxResults + 1, ct);
        }

        // 検査の指示と、結果の有無（docs/specs/missed-lab-follow-up.md 4.2節）。指示は、絞る日付の種類（確定した日・検査の日）でも分ける。
        var labOrders = new Dictionary<(StandardLabOrderPeriod Period, DateOnly? From, DateOnly? To), IReadOnlyDictionary<PatientId, IReadOnlyList<StandardLabOrder>>>();
        var labReports = new Dictionary<(DateOnly? From, DateOnly? To), IReadOnlyDictionary<PatientId, IReadOnlyList<StandardLabReport>>>();
        foreach (var group in queries.Where(q => q is { Kind: FhirQueryKind.ServiceRequestSearch } && existing.Contains(q.Patient!.Value)).GroupBy(q => (q!.OrderPeriod, q.From, q.To)))
        {
            labOrders[group.Key] = await services.GetRequiredService<IStandardApiLabReads>()
                .ListOrdersForPatientsAsync(group.Select(q => q!.Patient!.Value).Distinct().ToList(), group.Key.OrderPeriod, group.Key.From, group.Key.To, MaxResults + 1, ct);
        }

        foreach (var group in queries.Where(q => q is { Kind: FhirQueryKind.DiagnosticReportSearch } && existing.Contains(q.Patient!.Value)).GroupBy(q => (q!.From, q.To)))
        {
            labReports[group.Key] = await services.GetRequiredService<IStandardApiLabReads>()
                .ListReportsForPatientsAsync(group.Select(q => q!.Patient!.Value).Distinct().ToList(), group.Key.From, group.Key.To, MaxResults + 1, ct);
        }

        // 次回の目安（docs/specs/next-visit-follow-up.md 4節）。基準の日の下限だけで絞る（上限は解釈の段で 400）。
        var guides = new Dictionary<ValueTuple<DateOnly?>, IReadOnlyDictionary<PatientId, IReadOnlyList<StandardNextVisitGuide>>>();
        foreach (var group in queries.Where(q => q is { Kind: FhirQueryKind.FollowUpRequestSearch } && existing.Contains(q.Patient!.Value)).GroupBy(q => ValueTuple.Create(q!.From)))
        {
            guides[group.Key] = await services.GetRequiredService<IStandardApiNextVisitGuideReads>()
                .ListForPatientsAsync(group.Select(q => q!.Patient!.Value).Distinct().ToList(), group.Key.Item1, MaxResults + 1, ct);
        }

        // 担当医の表示名は、束の全体でまとめて1回引く。
        var physicianIds = appointments.Values.SelectMany(d => d.Values).Where(rows => rows.Count <= MaxResults).SelectMany(rows => rows).Select(r => r.AttendingPhysician).OfType<StaffId>()
            .Concat(encounters.Values.SelectMany(d => d.Values).Where(rows => rows.Count <= MaxResults).SelectMany(rows => rows).Select(r => r.AttendingPhysician))
            .Distinct().ToList();
        var names = physicianIds.Count == 0 ? new Dictionary<StaffId, string>() : await services.GetRequiredService<IStaffDirectory>().GetDisplayNamesAsync(physicianIds, ct);

        for (var i = 0; i < queries.Length; i++)
        {
            if (queries[i] is not { } query)
            {
                continue;
            }

            switch (query.Kind)
            {
                case FhirQueryKind.PatientByNumber:
                    if (query.Number is { } number && byNumber.TryGetValue(number, out var found))
                    {
                        audits[i] = new AuditEvent(AuditAction.FhirPatientRead, AuditOutcome.Succeeded) { Patient = found.PatientId };
                        results[i] = new EntryResult(200, FhirConversion.SearchSet([FhirConversion.ToPatient(found)]), 1);
                    }
                    else
                    {
                        audits[i] = new AuditEvent(AuditAction.FhirPatientSearched, AuditOutcome.Succeeded);
                        results[i] = new EntryResult(200, FhirConversion.SearchSet([]), 0);
                    }

                    break;

                case FhirQueryKind.PatientRead:
                    if (byId.TryGetValue(query.Patient!.Value, out var identity))
                    {
                        audits[i] = new AuditEvent(AuditAction.FhirPatientRead, AuditOutcome.Succeeded) { Patient = identity.PatientId };
                        results[i] = new EntryResult(200, FhirConversion.ToPatient(identity), 1);
                    }
                    else
                    {
                        // ないとき・別の医療機関のときは同じ 404（ADR-0015）。患者の情報を返さないので記録しない。
                        results[i] = Failure(404, "not-found", "リソースがありません。");
                    }

                    break;

                case FhirQueryKind.PatientCount:
                    // 監査には、検索の値も件数も患者も入れない（care-enrollment.md 5節）。応答は件数だけで、リソースは返さない（ログの件数は、返したリソースの数の 0）。
                    var total = await patients.CountAsync(query.Reading, query.BirthDate, ct);
                    audits[i] = new AuditEvent(AuditAction.FhirPatientCounted, AuditOutcome.Succeeded);
                    results[i] = new EntryResult(200, FhirConversion.CountOnly(total), 0);
                    break;

                default:
                {
                    var patient = query.Patient!.Value;
                    if (!existing.Contains(patient))
                    {
                        // 別の医療機関・存在しない患者は 0件（ないときと同じ本文）。患者の情報を返さないので記録しない。
                        results[i] = new EntryResult(200, FhirConversion.SearchSet([]), 0);
                        break;
                    }

                    var action = AuditActionOf(query.Kind);
                    List<Resource> resources;
                    int count;
                    if (query.Kind == FhirQueryKind.ServiceRequestSearch)
                    {
                        var rows = labOrders[(query.OrderPeriod, query.From, query.To)].TryGetValue(patient, out var list) ? list : [];
                        count = rows.Count;
                        resources = count > MaxResults ? [] : rows.Select(FhirConversion.ToServiceRequest).Cast<Resource>().ToList();
                    }
                    else if (query.Kind == FhirQueryKind.FollowUpRequestSearch)
                    {
                        var rows = guides[ValueTuple.Create(query.From)].TryGetValue(patient, out var list) ? list : [];
                        count = rows.Count;
                        resources = count > MaxResults ? [] : rows.Select(FhirConversion.ToFollowUpRequest).Cast<Resource>().ToList();
                    }
                    else if (query.Kind == FhirQueryKind.DiagnosticReportSearch)
                    {
                        var rows = labReports[(query.From, query.To)].TryGetValue(patient, out var list) ? list : [];
                        count = rows.Count;
                        resources = count > MaxResults ? [] : rows.Select(FhirConversion.ToDiagnosticReport).Cast<Resource>().ToList();
                    }
                    else if (query.Kind == FhirQueryKind.AppointmentSearch)
                    {
                        var rows = appointments[(query.From, query.To)].TryGetValue(patient, out var list) ? list : [];
                        count = rows.Count;
                        resources = count > MaxResults ? [] : rows.Select(r => FhirConversion.ToAppointment(r, names)).Where(r => Matches(query, r.Status?.ToString())).Cast<Resource>().ToList();
                    }
                    else
                    {
                        var rows = encounters[(query.From, query.To)].TryGetValue(patient, out var list) ? list : [];
                        count = rows.Count;
                        resources = count > MaxResults ? [] : rows.Select(r => FhirConversion.ToEncounter(r, names)).Where(r => Matches(query, r.Status?.ToString())).Cast<Resource>().ToList();
                    }

                    // 上限の判定は status で絞る前の件数で行う（fhir-read-api.md 16節）。超えれば切り詰めずに 422（監査は failed）。
                    if (count > MaxResults)
                    {
                        audits[i] = new AuditEvent(action, AuditOutcome.Failed) { Patient = patient };
                        results[i] = Failure(422, "too-costly", $"結果が {MaxResults} 件を超えます。期間を狭めてください（結果を切り詰めて返すことはしません）。");
                    }
                    else
                    {
                        audits[i] = new AuditEvent(action, AuditOutcome.Succeeded) { Patient = patient }; // 0件でも残す
                        results[i] = new EntryResult(200, FhirConversion.SearchSet(resources), resources.Count);
                    }

                    break;
                }
            }
        }

        if (audits.All(a => a is null))
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            return;
        }

        var recorder = services.GetRequiredService<IAuditRecorder>();
        foreach (var audit in audits.OfType<AuditEvent>())
        {
            recorder.Record(audit);
        }

        await unitOfWork.CommitAsync(ct);
    }

    /// <summary>status の絞り込み（カンマ区切りは「どれか」）。FHIR の符号（"noshow" など）で比べる。</summary>
    private static bool Matches(FhirQuery query, string? enumName)
    {
        if (query.Statuses is null)
        {
            return true;
        }

        return enumName is not null && query.Statuses.Any(code => string.Equals(code.Replace("-", string.Empty, StringComparison.Ordinal), enumName, StringComparison.OrdinalIgnoreCase));
    }

    private static AuditAction AuditActionOf(FhirQueryKind kind) => kind switch
    {
        FhirQueryKind.PatientRead => AuditAction.FhirPatientRead,
        FhirQueryKind.PatientByNumber => AuditAction.FhirPatientSearched,
        FhirQueryKind.PatientCount => AuditAction.FhirPatientCounted,
        FhirQueryKind.AppointmentSearch => AuditAction.FhirAppointmentsSearched,
        FhirQueryKind.EncounterSearch => AuditAction.FhirEncountersSearched,
        FhirQueryKind.ServiceRequestSearch => AuditAction.FhirServiceRequestsSearched,
        FhirQueryKind.FollowUpRequestSearch => AuditAction.FhirFollowUpRequestsSearched,
        FhirQueryKind.DiagnosticReportSearch => AuditAction.FhirDiagnosticReportsSearched,
        // 知らない種類を別の種類として記録しない（足し忘れに気づけるように止める。missed-lab-follow-up.md 4.3節）。
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static EntryResult Failure(int status, string issueCode, string message) => new(status, FhirConversion.Outcome(issueCode, message), 0);

    private static EntryResult[] Complete(EntryResult?[] results) =>
        results.Select(r => r ?? throw new InvalidOperationException("束の entry に結果のないものがあります。")).ToArray();

    private FhirReadResponse Single(FhirReadRequest request, EntryResult result)
    {
        var resourceType = Safe(request.ResourceType);
        LogRead(logger, resourceType, result.Status, result.Count);
        return new FhirReadResponse(result.Status, FhirConversion.Serialize(result.Body));
    }

    private FhirReadResponse BatchFailure(IReadOnlyList<FhirReadRequest> entries, long started, int status, string issueCode, string message)
    {
        WriteBatchLog(entries, "-", status, started);
        return new FhirReadResponse(status, FhirConversion.Serialize(FhirConversion.Outcome(issueCode, message)));
    }

    private void WriteBatchLog(IReadOnlyList<FhirReadRequest> entries, string entryStatuses, int status, long started)
    {
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        var total = entries.Count;
        var patients = CountKind(entries, "Patient");
        var appointments = CountKind(entries, "Appointment");
        var encounters = CountKind(entries, "Encounter");
        var labOrders = CountKind(entries, "ServiceRequest");
        var labReports = CountKind(entries, "DiagnosticReport");
        var others = total - patients - appointments - encounters - labOrders - labReports;
        var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        LogBatch(logger, total, patients, appointments, encounters, labOrders, labReports, others, entryStatuses, status, elapsed);
    }

    private static int CountKind(IReadOnlyList<FhirReadRequest> entries, string resourceType) =>
        entries.Count(e => string.Equals(e.ResourceType, resourceType, StringComparison.Ordinal));

    /// <summary>状態コードごとの数（例：「200×98, 422×2」）。患者の情報は入らない。</summary>
    private static string StatusSummary(IEnumerable<EntryResult> results) =>
        string.Join(", ", results.GroupBy(r => r.Status).OrderBy(g => g.Key).Select(g => $"{g.Key}×{g.Count()}"));

    /// <summary>ログに出すリソースの種類（知らない値はそのまま出さない）。</summary>
    private static string Safe(string? resourceType) =>
        resourceType is "metadata" or "Patient" or "Appointment" or "Encounter" or "ServiceRequest" or "DiagnosticReport" ? resourceType : "other";

    // アプリのログには、リソースの種類・状態コード・件数だけを出す（要求の引数・患者番号・ID は出さない。6.6節）。相関IDはログの仕組みが付ける。
    [LoggerMessage(EventId = 9302, Level = LogLevel.Error, Message = "標準 API の読みの拒否を記録できませんでした：{DeniedCount} 件")]
    private static partial void LogDenialRecordFailed(ILogger logger, int deniedCount);

    [LoggerMessage(EventId = 9301, Level = LogLevel.Information, Message = "標準 API の読み：{ResourceType} → {StatusCode}（{Count} 件）")]
    private static partial void LogRead(ILogger logger, string resourceType, int statusCode, int count);

    // 束1回につき1行（fhir-read-batch.md 6.4節）。entry ごとの行は出さない。
    [LoggerMessage(EventId = 9303, Level = LogLevel.Information,
        Message = "標準 API の読みの束：{EntryCount} 個（Patient {PatientCount}・Appointment {AppointmentCount}・Encounter {EncounterCount}・ServiceRequest {LabOrderCount}・DiagnosticReport {LabReportCount}・その他 {OtherCount}）→ {StatusCode}、entry の状態 {EntryStatuses}、{ElapsedMs} ms")]
    private static partial void LogBatch(ILogger logger, int entryCount, int patientCount, int appointmentCount, int encounterCount, int labOrderCount, int labReportCount, int otherCount,
        string entryStatuses, int statusCode, long elapsedMs);
}

/// <summary>
/// 内蔵のクライアント zero-care-support に結び付けた読みの口（4.2節）。クライアントを登録のときに固定して持ち、呼ぶ側がクライアントを選ぶ道はない。
/// この口の型（IFhirReadPort）を参照できる部品は構造の試験で3つに限る（4.1節、T-S1）。
/// </summary>
internal sealed class ZeroCareSupportReadPort(FhirReadService service) : IFhirReadPort
{
    public Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken) =>
        service.ReadAsync(FhirClients.ZeroCareSupport, request, cancellationToken);

    public Task<FhirReadResponse> ReadBatchAsync(IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken) =>
        service.ReadBatchAsync(FhirClients.ZeroCareSupport, entries, cancellationToken);
}
