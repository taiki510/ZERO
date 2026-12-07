using System.Data.Common;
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
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.FhirApi;

/// <summary>
/// 読みの処理（docs/specs/fhir-read-api.md 4.2・4.3・7・8.1節）。クライアントを引数に取り、ほかのモジュールからは呼べない（internal）。
/// 同じプロセスの呼び出しは <see cref="ZeroCareSupportReadPort"/>（内蔵のクライアントに結び付いた IFhirReadPort）から来る。
/// HTTP の受け口（M6）を足すときは、トークンから決めたクライアントでこのメソッドを直接呼ぶ（7.3節）。
/// 医療機関と職員は、呼んだ側の要求のスコープ（<see cref="ITenantContext"/>・<see cref="ICurrentUser"/>）から読み、要求の値からは決めない。
/// 読みは新しいサービスのスコープ（自分の接続とトランザクション）で行う。呼んだ側のトランザクションと混ざらない（4.3節の2）。
/// </summary>
internal sealed partial class FhirReadService(IServiceScopeFactory scopes, ITenantContext tenant, ICurrentUser user, ILogger<FhirReadService> logger)
{
    /// <summary>1回の検索の結果の上限（5.1節）。超えれば切り詰めずに 422。</summary>
    internal const int MaxResults = 500;

    /// <summary>1回の読みの時間の上限（4.3節の5。care-followup.md 4.2 の連携元の読みの上限と同じ）。拒否の記録の時間の上限も同じ値。</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<FhirReadResponse> ReadAsync(FhirClient client, FhirReadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);

        // 7.1 の1：医療機関（と職員）。どちらかがなければ何も読まない。職員のいない呼び出し（夜間の自動の抽出など）は受け付けない（13節）。
        if (tenant.Current is not { } currentTenant || user.StaffId is not { } staff || user.UserId is null)
        {
            return Respond(request, 401, "login", "ログインした職員の要求のスコープから呼んでください。");
        }

        var routing = FhirQueryParser.Route(request);
        if (routing.Query is not { } query)
        {
            return Respond(request, routing.Status!.Value, routing.IssueCode!, routing.Message!);
        }

        if (query.Kind == FhirQueryKind.Metadata)
        {
            return query.Error is { } metadataError
                ? Respond(request, 400, "invalid", metadataError)
                : Ok(request, FhirConversion.Capability(), 0);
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

            // 7.1 の2：クライアントの範囲。7.1 の3：操作した職員が、クライアントに結び付けた操作のどれかを持つか。
            var allowed = client.Allows(query.ResourceType, query.Interaction)
                          && await StaffMayReadAsync(services, client, staff, authorizationToken);
            if (!allowed)
            {
                try
                {
                    await RecordDenialAsync(services, unitOfWork, query, authorizationToken);
                }
                catch (Exception ex) when (ex is DbException or DbUpdateException or CommitOutcomeUnknownException or TimeoutException
                                           || (ex is OperationCanceledException && authorizationTimeout.IsCancellationRequested))
                {
                    // 拒むこと自体は変えない（403 のまま。OperationDenialRecorder と同じ扱い）。記録に失敗したことだけをログに残す。
                    LogDenialRecordFailed(logger, query.ResourceType);
                }

                return Respond(request, 403, "forbidden", "この読みは許されていません。");
            }

            // 7.1 の5：検索の引数の確かめ。
            if (query.Error is { } error)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
                return Respond(request, 400, "invalid", error);
            }

            cancellationToken.ThrowIfCancellationRequested(); // 呼んだ側が取り消していれば、読みは返さない
            var response = await ReadCoreAsync(services, unitOfWork, request, query, readToken);
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // 呼んだ側の取り消しには従う（読みは返さない）
        }
        catch (Exception ex) when (ex is OperationCanceledException or DbException or DbUpdateException or CommitOutcomeUnknownException or TimeoutException)
        {
            // 時間切れ・DB の失敗・監査が書けない（ADR-0012：監査が書けなければ読みも返さない）。
            return Respond(request, 503, "transient", "いま読めません。時間をおいて読み直してください。");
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
    /// 拒否の記録（access.authorization_denial）と監査（fhir.* の denied）を同じトランザクションで書く。患者の欄は、要求の患者がいまの医療機関にいるときだけ入れる
    /// （ほかの医療機関の患者の有無を記録の差で見せない。8.1節）。番号の検索で拒んだときは番号を引かない（患者の欄なし）。
    /// </summary>
    private static async System.Threading.Tasks.Task RecordDenialAsync(IServiceProvider services, IUnitOfWork unitOfWork, FhirQuery query, CancellationToken cancellationToken)
    {
        var action = AuditActionOf(query.Kind);
        PatientId? patient = null;
        if (query.Patient is { } requested && await services.GetRequiredService<IPatientDirectory>().ExistsAsync(requested, cancellationToken))
        {
            patient = requested;
        }

        await services.GetRequiredService<IAuthorizationDenialLog>().RecordAsync(action.Code, cancellationToken);
        services.GetRequiredService<IAuditRecorder>().Record(new AuditEvent(action, AuditOutcome.Denied) { Patient = patient });
        await unitOfWork.CommitAsync(cancellationToken);
    }

    private async Task<FhirReadResponse> ReadCoreAsync(IServiceProvider services, IUnitOfWork unitOfWork, FhirReadRequest request, FhirQuery query, CancellationToken ct)
    {
        var patients = services.GetRequiredService<IPatientDirectory>();
        var audit = services.GetRequiredService<IAuditRecorder>();
        await unitOfWork.BeginAsync(ct);
        switch (query.Kind)
        {
            case FhirQueryKind.PatientByNumber:
            {
                var found = query.Number is { } number ? await patients.FindByNumberAsync(number, ct) : null;
                var banner = found is { } id ? await patients.GetBannerAsync(id, ct) : null;
                if (banner is null)
                {
                    audit.Record(new AuditEvent(AuditAction.FhirPatientSearched, AuditOutcome.Succeeded));
                    await unitOfWork.CommitAsync(ct);
                    return Ok(request, FhirConversion.SearchSet([]), 0);
                }

                var version = await patients.GetCurrentDemographicsVersionAsync(banner.PatientId, ct);
                audit.Record(new AuditEvent(AuditAction.FhirPatientRead, AuditOutcome.Succeeded) { Patient = banner.PatientId });
                await unitOfWork.CommitAsync(ct);
                return Ok(request, FhirConversion.SearchSet([FhirConversion.ToPatient(banner, version)]), 1);
            }

            case FhirQueryKind.PatientRead:
            {
                var banner = await patients.GetBannerAsync(query.Patient!.Value, ct);
                if (banner is null)
                {
                    // ないとき・別の医療機関のときは同じ 404（ADR-0015）。患者の情報を返さないので記録しない。
                    await unitOfWork.RollbackAsync(CancellationToken.None);
                    return Respond(request, 404, "not-found", "リソースがありません。");
                }

                var version = await patients.GetCurrentDemographicsVersionAsync(banner.PatientId, ct);
                audit.Record(new AuditEvent(AuditAction.FhirPatientRead, AuditOutcome.Succeeded) { Patient = banner.PatientId });
                await unitOfWork.CommitAsync(ct);
                return Ok(request, FhirConversion.ToPatient(banner, version), 1);
            }

            default:
            {
                var patient = query.Patient!.Value;
                if (!await patients.ExistsAsync(patient, ct))
                {
                    // 別の医療機関・存在しない患者は 0件（ないときと同じ本文）。患者の情報を返さないので記録しない。
                    await unitOfWork.RollbackAsync(CancellationToken.None);
                    return Ok(request, FhirConversion.SearchSet([]), 0);
                }

                var action = AuditActionOf(query.Kind);
                var staff = services.GetRequiredService<IStaffDirectory>();
                List<Resource> resources;
                if (query.Kind == FhirQueryKind.AppointmentSearch)
                {
                    var rows = await services.GetRequiredService<IAppointmentDirectory>().ListForPatientAsync(patient, query.From, query.To, MaxResults + 1, ct);
                    if (rows.Count > MaxResults)
                    {
                        return await TooCostlyAsync(request, unitOfWork, audit, action, patient, ct);
                    }

                    var names = await staff.GetDisplayNamesAsync(rows.Select(r => r.AttendingPhysician).OfType<StaffId>().Distinct().ToList(), ct);
                    resources = rows.Select(r => FhirConversion.ToAppointment(r, names)).Where(r => Matches(query, r.Status?.ToString())).Cast<Resource>().ToList();
                }
                else
                {
                    var rows = await services.GetRequiredService<IEncounterDirectory>().ListForPatientAsync(patient, query.From, query.To, MaxResults + 1, ct);
                    if (rows.Count > MaxResults)
                    {
                        return await TooCostlyAsync(request, unitOfWork, audit, action, patient, ct);
                    }

                    var names = await staff.GetDisplayNamesAsync(rows.Select(r => r.AttendingPhysician).Distinct().ToList(), ct);
                    resources = rows.Select(r => FhirConversion.ToEncounter(r, names)).Where(r => Matches(query, r.Status?.ToString())).Cast<Resource>().ToList();
                }

                audit.Record(new AuditEvent(action, AuditOutcome.Succeeded) { Patient = patient }); // 0件でも残す
                await unitOfWork.CommitAsync(ct);
                return Ok(request, FhirConversion.SearchSet(resources), resources.Count);
            }
        }
    }

    private async Task<FhirReadResponse> TooCostlyAsync(FhirReadRequest request, IUnitOfWork unitOfWork, IAuditRecorder audit, AuditAction action, PatientId patient, CancellationToken ct)
    {
        audit.Record(new AuditEvent(action, AuditOutcome.Failed) { Patient = patient });
        await unitOfWork.CommitAsync(ct);
        return Respond(request, 422, "too-costly", $"結果が {MaxResults} 件を超えます。期間を狭めてください（結果を切り詰めて返すことはしません）。");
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
        FhirQueryKind.AppointmentSearch => AuditAction.FhirAppointmentsSearched,
        _ => AuditAction.FhirEncountersSearched,
    };

    private FhirReadResponse Ok(FhirReadRequest request, Resource resource, int count)
    {
        var resourceType = Safe(request.ResourceType);
        LogRead(logger, resourceType, 200, count);
        return new FhirReadResponse(200, FhirConversion.Serialize(resource));
    }

    private FhirReadResponse Respond(FhirReadRequest request, int status, string issueCode, string message)
    {
        var resourceType = Safe(request.ResourceType);
        LogRead(logger, resourceType, status, 0);
        return new FhirReadResponse(status, FhirConversion.Serialize(FhirConversion.Outcome(issueCode, message)));
    }

    /// <summary>ログに出すリソースの種類（知らない値はそのまま出さない）。</summary>
    private static string Safe(string? resourceType) =>
        resourceType is "metadata" or "Patient" or "Appointment" or "Encounter" ? resourceType : "other";

    // アプリのログには、リソースの種類・状態コード・件数だけを出す（要求の引数・患者番号・ID は出さない。6.6節）。相関IDはログの仕組みが付ける。
    [LoggerMessage(EventId = 9302, Level = LogLevel.Error, Message = "標準 API の読みの拒否を記録できませんでした：{ResourceType}")]
    private static partial void LogDenialRecordFailed(ILogger logger, string resourceType);

    [LoggerMessage(EventId = 9301, Level = LogLevel.Information, Message = "標準 API の読み：{ResourceType} → {StatusCode}（{Count} 件）")]
    private static partial void LogRead(ILogger logger, string resourceType, int statusCode, int count);
}

/// <summary>
/// 内蔵のクライアント zero-care-support に結び付けた読みの口（4.2節）。クライアントを登録のときに固定して持ち、呼ぶ側がクライアントを選ぶ道はない。
/// この口の型（IFhirReadPort）を参照できる部品は構造の試験で3つに限る（4.1節、T-S1）。
/// </summary>
internal sealed class ZeroCareSupportReadPort(FhirReadService service) : IFhirReadPort
{
    public Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken) =>
        service.ReadAsync(FhirClients.ZeroCareSupport, request, cancellationToken);
}
