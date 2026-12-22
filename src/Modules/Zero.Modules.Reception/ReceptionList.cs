using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>
/// 受付一覧の組み立て（docs/specs/reception-list-remaining.md 7.1・7.4）。一覧の口（<c>GET /api/encounters</c>）と読み直しの口
/// （<c>GET /api/encounters/refresh</c>）の両方がこれを使い、版（listVersion）も同じ中身から作る（版のための別の組み立てを作らない。項目を足したときに版が漏れないため）。
/// 作業の単位のトランザクションの中で呼ぶ。監査は呼ぶ側が積む。
/// </summary>
internal sealed class ReceptionListBuilder(
    EncounterStore store, IPatientDirectory patients, IStaffDirectory staff, IEncounterBillingStatusSource billing, IEncounterRecordStateSource recordStates,
    IEncounterOrderStateSource orderStates, IEnumerable<IEncounterRevertBlockers> blockers, ReceptionSettingStore settings, NextVisitFactsStore nextVisits)
{
    /// <summary>版を作る直列化（応答と同じ Web の既定。キーの名前は組み立てで決めている）。</summary>
    private static readonly JsonSerializerOptions VersionJson = new(JsonSerializerDefaults.Web);

    /// <summary>一覧の中身（serverNow と listVersion を除く。項目の順は応答と同じ）と、その版。</summary>
    public async Task<(Dictionary<string, object?> Content, string Version)> BuildAsync(DateOnly today, CancellationToken ct)
    {
        var rows = await (from e in store.Db.Encounters.AsNoTracking()
                          join s in store.Db.States.AsNoTracking() on e.Id equals s.EncounterId
                          join d in store.Db.Departments.AsNoTracking() on e.DepartmentId equals d.Id
                          where e.ServiceDate == today
                          orderby e.AcceptedAt, e.Id
                          select new { e, s.Status, s.LastSequence, DepartmentCode = d.Code, DepartmentName = d.Name }).ToListAsync(ct);

        // 識別情報は患者ごとの今の版から、患者IDを鍵にして組み合わせる（受付の行に氏名を写していない。並び順で組み合わせない。HZ-010・HZ-108）。
        var banners = await patients.GetBannersAsync(rows.Select(r => r.e.PatientId).Distinct().ToList(), ct);
        var summaries = rows.Select(r => new EncounterSummary(r.e.Id, r.e.PatientId, r.e.ServiceDate, r.e.AcceptedAt, r.e.DepartmentId, r.DepartmentCode, r.DepartmentName,
            r.e.AttendingPhysician, VisitKinds.Parse(r.e.VisitKind), EncounterStatusCodes.Parse(r.Status), r.e.AppointmentId)).ToList();
        var statuses = await billing.GetStatusesAsync(summaries, ct);
        var records = await recordStates.GetAsync(rows.Select(r => r.e.Id).ToList(), ct);
        var orders = await ReceptionEndpoints.OrderStatesAsync(store, orderStates, summaries, ct);
        var insurance = await EncounterInsuranceReads.SummariesAsync(store.Db, rows.Select(r => r.e.Id).ToList(), ct);
        var nextAppointments = await ReceptionEndpoints.NextAppointmentsAsync(nextVisits, summaries, ct);

        // 手での戻し（4.2・4.5・7.1）：遷移の事実は Reception の行だけで決め、会計連携の止めは戻せる行だけに聞く（ロックは取らない。操作はロックの下でやり直す）。
        var facts = await RevertRules.FactsAsync(store.Db, rows.Select(r => r.e.Id).ToList(), ct);
        TransitionFacts FactsOf(EncounterId id) => facts.TryGetValue(id, out var f) ? f : TransitionFacts.None;
        var targets = rows.ToDictionary(r => r.e.Id, r => RevertRules.TargetOf(r.Status, FactsOf(r.e.Id)));
        var blocked = await RevertRules.BlockersAsync(blockers, summaries.Where(s => targets[s.EncounterId] is not null).ToList(), ct);

        var staffIds = rows.Select(r => r.e.AttendingPhysician)
            .Concat(facts.Values.Where(f => f.LastManualRevert?.ChangedBy is not null).Select(f => f.LastManualRevert!.ChangedBy!.Value));
        var people = await ReceptionEndpoints.StaffRefsAsync(staff, staffIds, ct);
        var labels = await settings.ReadLabelsAsync(ct);

        var items = rows.Select(r =>
        {
            var banner = banners.TryGetValue(r.e.PatientId, out var b)
                ? b
                : throw new InvalidOperationException("受付の患者の識別情報を読めませんでした。");
            var link = statuses.TryGetValue(r.e.Id, out var v) ? v : BillingLinkStatusView.NotSubmitted(false);
            var fact = FactsOf(r.e.Id);

            // 戻した「診察中」（一度「診察終了」に進んだ受付）にも、記録・処方がすべて取消の印を出す（4.5 の2）。
            var revertedFromFinished = r.Status == EncounterStatusCodes.InExamination && fact.EverFinished;
            var lastRevert = fact.LastManualRevert;
            return new
            {
                encounterId = r.e.Id.Value,
                status = r.Status,
                statusSequence = r.LastSequence,
                patientId = banner.PatientId.Value,
                patientNumber = banner.PatientNumber.ToString(),
                name = banner.Name,
                nameKana = banner.NameKana,
                birthDate = ReceptionEndpoints.Iso(banner.BirthDate),
                age = banner.Age,
                sex = ReceptionEndpoints.SexCode(banner.Sex),
                hasSameKana = banner.HasSameKana,
                hasActiveIdentityLink = banner.ActiveIdentityLinks.Count > 0,
                acceptedAt = r.e.AcceptedAt,
                department = new { id = r.e.DepartmentId.Value, code = r.DepartmentCode, name = r.DepartmentName },
                attendingPhysician = people(r.e.AttendingPhysician),
                visitKind = r.e.VisitKind,
                appointmentId = r.e.AppointmentId?.Value,
                billing = ReceptionEndpoints.BillingJson(link),

                // 記録がすべて取消された「診察終了」「会計待ち」「会計済み」と、戻した「診察中」の受付の印（#422、record-corrections.md 7.5、#545 の 4.5）。
                recordsAllVoided = (r.Status is EncounterStatusCodes.ExaminationFinished or EncounterStatusCodes.AwaitingBilling or EncounterStatusCodes.Settled || revertedFromFinished)
                    && records.TryGetValue(r.e.Id, out var rs) && rs.AllVoided,

                // 「本日の検査あり」の数（REQ-410 の5、lab-orders-and-nutrition-requests.md 6.6）。検査の名前は返さない（医事職員も見る）。取消した受付は0。
                labDueCount = r.Status != EncounterStatusCodes.Cancelled && orders.TryGetValue(r.e.Id, out var ol) ? ol.LabDueCount : 0,

                // 次回の目安の要約・「次回の検査あり」・次の予約（#539、next-visit-guide.md 6.5）。メモの中身・検査の名前は返さない。取消した受付は出さない。
                nextVisitGuide = r.Status != EncounterStatusCodes.Cancelled && orders.TryGetValue(r.e.Id, out var og) ? ReceptionEndpoints.NextVisitGuideJson(og.NextVisitGuide) : null,
                nextVisitLabCount = r.Status != EncounterStatusCodes.Cancelled && orders.TryGetValue(r.e.Id, out var on) ? on.NextVisitLabCount : 0,
                nextAppointment = nextAppointments.TryGetValue(r.e.Id, out var na) ? ReceptionEndpoints.NextAppointmentJson(na) : null,

                // 処方の印（#540、prescriptions.md 15.7）：処方はすべて取消（診察終了・会計待ち・戻した診察中）、処方の訂正中、処方箋の再発行が要る。
                prescriptionsAllCancelled = (r.Status is EncounterStatusCodes.ExaminationFinished or EncounterStatusCodes.AwaitingBilling || revertedFromFinished)
                    && orders.TryGetValue(r.e.Id, out var os) && os.AllCancelled,
                prescriptionCorrectionInProgress = orders.TryGetValue(r.e.Id, out var oc) && oc.HasOpenCorrectionDraft,
                prescriptionSlipReissueRequired = orders.TryGetValue(r.e.Id, out var op) && op.SlipReissueRequired,
                prescriptionSlipSettlementRequired = orders.TryGetValue(r.e.Id, out var osl) && osl.SlipSettlementRequired, // #541、prescription-slips.md 4.3

                // 受付の資格確認のまとめと、保険が選ばれているか（#530、reception-insurance.md 6.3・6.4節）。
                eligibility = EligibilityCodes.Summary(insurance[r.e.Id].Summary),
                insuranceSelected = insurance[r.e.Id].InsuranceSelected,

                // 手での戻し（#545、7.1）。理由は返さない（履歴で読む）。
                revert = RevertRules.RevertJson(targets[r.e.Id], r.Status, blocked.TryGetValue(r.e.Id, out var bl) ? bl : null),
                lastManualRevert = lastRevert is null || lastRevert.ChangedBy is not { } revertedBy
                    ? null
                    : new { at = lastRevert.ChangedAt, by = people(revertedBy), from = lastRevert.FromStatus },
                manualRevertCount = fact.ManualRevertCount,
            };
        }).ToList();

        var content = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["serviceDate"] = ReceptionEndpoints.Iso(today),
            ["statusLabels"] = labels.Labels,
            ["statusLabelsSource"] = labels.Source,
            ["viewerStaffId"] = store.CurrentStaff.Value,
            ["items"] = items,
        };
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content, VersionJson));
        return (content, Base64Url(hash));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>一覧の応答（中身に serverNow・listVersion を足し、changed があればそれも）。</summary>
    public static Dictionary<string, object?> Response(Dictionary<string, object?> content, string version, DateTimeOffset now, bool? changed = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (changed is { } c)
        {
            body["changed"] = c;
        }

        body["serviceDate"] = content["serviceDate"];
        body["serverNow"] = now;
        body["listVersion"] = version;
        foreach (var key in new[] { "statusLabels", "statusLabelsSource", "viewerStaffId", "items" })
        {
            body[key] = content[key];
        }

        return body;
    }

    /// <summary>今日でなければ false（一覧と読み直しの口は今日の受付だけ。visit-flow.md 7.1・8節）。</summary>
    public static bool IsToday(string? serviceDate, DateOnly today) =>
        serviceDate is null
        || (DateOnly.TryParseExact(serviceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var asked) && asked == today);
}

/// <summary>一覧の読み直しの口（7.4）と状態の表示名を読む口（7.5）。</summary>
internal static class ReceptionListEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        // 無操作の時刻を進めない（ADR-0032 と同じ。人の操作がなければ自動ロック・失効は来る）。ロック中のセッションは権限の方針で拒まれる。
        api.MapGet("/encounters/refresh", RefreshAsync).RequireOperation(Operation.AppointmentManageView).WithMetadata(DoesNotExtendSessionMetadata.Instance);

        // 認証だけ（業務画面に進めるセッション。既定の方針）。患者の情報を返さないので監査を積まない。
        api.MapGet("/reception/status-labels", StatusLabelsAsync);
    }

    private static async Task<IResult> RefreshAsync(
        string? serviceDate, string? knownVersion, EncounterStore store, ReceptionListBuilder builder, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        var (now, today) = await store.ClockAsync(ct);
        if (!ReceptionListBuilder.IsToday(serviceDate, today))
        {
            await unitOfWork.RollbackAsync(ct);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["serviceDate"] = ["今日の受付だけを見られます"] });
        }

        var (content, version) = await builder.BuildAsync(today, ct);
        if (knownVersion is not null && string.Equals(knownVersion, version, StringComparison.Ordinal))
        {
            // 変わっていない：患者情報を返さないので監査を積まない。
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(new { changed = false, listVersion = version, serverNow = now });
        }

        recorder.Record(new AuditEvent(AuditAction.ReceptionListRefreshed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(ReceptionListBuilder.Response(content, version, now, changed: true));
    }

    private static async Task<IResult> StatusLabelsAsync(ReceptionSettingStore settings, IUnitOfWork unitOfWork, CancellationToken ct)
    {
        var labels = await settings.ReadLabelsAsync(ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new { statusLabels = labels.Labels, statusLabelsSource = labels.Source });
    }
}
