using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>照会の結果の符号（billing_link.settlement_inquiry の outcome。billing-link-m3.md 14.5）。</summary>
internal static class SettlementOutcomes
{
    public const string Found = "found";
    public const string NotFound = "not_found";
    public const string Ambiguous = "ambiguous";
    public const string PatientMismatch = "patient_mismatch";
    public const string Unavailable = "unavailable";
}

/// <summary>照会の原因の符号（14.4 の表・14.5 の CHECK と同じ一覧）。</summary>
internal static class SettlementCauses
{
    public const string PatientNotFound = "patient_not_found";
    public const string PatientNumberDiffers = "patient_number_differs";
    public const string IdentityDiffers = "identity_differs";
    public const string IdentityNotComparable = "identity_not_comparable";
    public const string NotDelivered = "not_delivered";
    public const string AuthFailure = "auth_failure";
    public const string IncomeListTruncated = "income_list_truncated";
    public const string VisitListUnavailable = "visit_list_unavailable";
    public const string MultipleInvoiceGroups = "multiple_invoice_groups";
    public const string ReceiptVisitsNotOne = "receipt_visits_not_one";
    public const string MultipleZeroEncounters = "multiple_zero_encounters";
    public const string InvoiceSettledElsewhere = "invoice_settled_elsewhere";
}

/// <summary>
/// 会計の結果の照会と「会計済み」（docs/specs/billing-link-m3.md 14節、#542、REQ-510 の1〜4・REQ-502 の3。危険事象 HZ-106・HZ-129・HZ-130）。
/// ZERO は金額を計算しない（ADR-0006）。照会は相手の伝票を受付・患者と照らし（14.4 の表）、照らして言い切れるときだけ found にする。外への呼び出しは
/// トランザクションの外で行い、結果は受付の行をロックしたトランザクションで書く（ADR-0023 決定6、13.6）。会計済みは Reception の公開メソッドで受付を進める
/// （ADR-0023 決定3・6）。応答・ログ・監査に、レセコンの患者番号・伝票番号・金額を出さない（金額は照会の 201 と読みの口の応答だけ）。
/// </summary>
internal sealed class SettlementOperations(
    BillingLinkDbContext db, EncounterLedgerReader snapshots, AdapterInvoker invoker, IEncounterProgress progress, IEncounterDirectory encounters,
    IPatientDirectory patients, IStaffDirectory staff, BillingLinkSettingStore settings, IAuthorizationDenialLog denials, IUnitOfWork unitOfWork,
    IAuditRecorder recorder, ICurrentUser user, ITenantContext tenant)
{
    /// <summary>拒否の記録を書く時間の上限（要求の取り消しとはつながない。lessons の「監査・拒否の記録の書き込みに RequestAborted を渡さない」）。</summary>
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    private const string ConfirmationKeyIndex = "ux_settlement_confirmation_idempotency_key";
    private const string ConfirmedInvoiceIndex = "ux_settlement_confirmed_invoice_number";
    private const string ConfirmationEncounterIndex = "ux_settlement_confirmation_encounter";

    private StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が会計連携の操作を呼びました。");

    private NpgsqlConnection Connection => (NpgsqlConnection)unitOfWork.Connection;

    private NpgsqlTransaction Transaction => (NpgsqlTransaction)unitOfWork.Transaction;

    // ======================= 照会（14.4） =======================

    public async Task<IResult> InquireAsync(EncounterId encounterId, JsonElement body, CancellationToken ct)
    {
        // 1. 入力。
        var input = RequestBody.Read(body, "patientId");
        var patient = BillingOperations.ReadPatientId(input);
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        // 2・3. トランザクションの外の読み（ロックなし。素早く断る）。
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        if (summary.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(summary, ct);
        }

        if (summary.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(EncounterCancelled(), ct);
        }

        var (context, refusal) = await ReadContextAsync(summary, ct);
        if (refusal is not null)
        {
            return await RollbackAsync(refusal, ct);
        }

        var link = context!;
        var identityKey = await patients.GetIdentityKeyAsync(summary.PatientId, ct);
        var settleOnFound = await settings.ReadSettleOnInvoiceFoundAsync(ct);
        await unitOfWork.RollbackAsync(ct);

        // 4・5. 部品を呼び、表の1〜10 で照らす（トランザクションの外）。
        var decision = await DecideAsync(link, identityKey);

        // 6. 受付のロックの下で書く。
        var locked = await progress.LockAsync(encounterId, ct) ?? throw new InvalidOperationException("受付が見えなくなりました。");
        if (locked.Status == EncounterStatus.Cancelled)
        {
            return await RollbackAsync(EncounterCancelled(), ct);
        }

        var (again, changed) = await ReadContextAsync(summary, ct);
        if (changed is not null)
        {
            return await RollbackAsync(changed, ct);
        }

        if (again!.LinkId != link.LinkId)
        {
            return await RollbackAsync(NotLinked(), ct);
        }

        if (decision.Outcome == SettlementOutcomes.Found)
        {
            decision = await ZeroSideAsync(summary, link, decision, ct); // 表の11・12（ZERO の側の読み。ロックの下で読む）
        }

        var inquiry = await InsertInquiryAsync(summary, link, decision, ct);
        var target = new AuditTarget(AuditTargetType.SettlementInquiry, AuditTargetId.From(inquiry.Id));
        recorder.Record(new AuditEvent(AuditAction.BillingLinkSettlementInquired, AuditOutcome.Succeeded) { Patient = summary.PatientId, Target = target });
        if (decision.Outcome == SettlementOutcomes.PatientMismatch)
        {
            recorder.Record(new AuditEvent(AuditAction.BillingLinkSettlementPatientMismatch, AuditOutcome.Denied) { Patient = summary.PatientId, Target = target });
        }

        // 6.4 自動の会計済み（14.8。既定は使わない）。found のときだけ、同じトランザクションで 14.6 の手順5・6 を行う（主体は照会した職員）。
        string? autoSettleSkipped = null;
        if (decision.Outcome == SettlementOutcomes.Found && settleOnFound)
        {
            autoSettleSkipped = await AutoSettleAsync(locked, summary, inquiry, decision, ct);
        }

        await unitOfWork.CommitAsync(ct);
        var view = await ReadViewAsync(summary, ct);
        await unitOfWork.RollbackAsync(ct);
        object response = autoSettleSkipped is null ? new { settlement = view } : new { settlement = view, autoSettleSkipped };
        return Results.Created($"/api/encounters/{encounterId}/settlement", response);
    }

    /// <summary>照会の手順2・3 の読み（結び付け・取消の送信・患者の対応）。断るなら 409 を返す。</summary>
    private async Task<(LinkContext? Context, IResult? Refusal)> ReadContextAsync(EncounterSummary summary, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var link = await db.VisitLinks.AsNoTracking().Where(l => l.EncounterId == summary.EncounterId)
            .Select(l => new { l.Id, l.ExternalPatientNumber, l.ServiceDate, l.ReceiptDepartmentCode, l.PatientId })
            .SingleOrDefaultAsync(ct);
        if (link is null || link.PatientId != summary.PatientId)
        {
            return (null, NotLinked());
        }

        if ((await snapshots.ReadAsync(summary.EncounterId, ct)).ReceiptVisitCancelled)
        {
            return (null, BillingOperations.Problem(StatusCodes.Status409Conflict, "receipt-visit-cancelled",
                "レセコンの受付を取り消しているため、会計の結果を照会できません"));
        }

        var current = await db.CurrentLinks.AsNoTracking().Where(c => c.PatientId == summary.PatientId).Select(c => c.ExternalPatientNumber).SingleOrDefaultAsync(ct);
        if (current != link.ExternalPatientNumber)
        {
            return (null, PatientLinkChanged());
        }

        if (!ExternalPatientNumber.TryParse(link.ExternalPatientNumber, out var number) || !ReceiptDepartmentCode.TryParse(link.ReceiptDepartmentCode, out var department))
        {
            throw new InvalidOperationException("結び付けの患者番号・診療科の形が誤っています。");
        }

        return (new LinkContext(link.Id, number, link.ServiceDate, department), null);
    }

    /// <summary>14.4 の表の1〜10（部品の答えと、レセコンの受付の一覧）。トランザクションの外で呼ぶ。</summary>
    private async Task<SettlementDecision> DecideAsync(LinkContext link, PatientIdentityKey? identityKey)
    {
        var call = await invoker.FindSettlementsAsync(new ReceiptSettlementQuery(tenant.Required, link.Number, link.ServiceDate));
        if (call.UnavailableCause is { } unavailable)
        {
            return new(SettlementOutcomes.Unavailable, unavailable, null, []);
        }

        if (call.PatientNotFound || call.List is not { } list)
        {
            return new(SettlementOutcomes.PatientMismatch, SettlementCauses.PatientNotFound, null, []);
        }

        if (list.Patient.Value != link.Number.Value)
        {
            return new(SettlementOutcomes.PatientMismatch, SettlementCauses.PatientNumberDiffers, null, []);
        }

        switch (ReceiptVisitOperations.IdentityMatch(list.PatientIdentity, identityKey))
        {
            case "match":
                break;
            case "mismatch":
                return new(SettlementOutcomes.PatientMismatch, SettlementCauses.IdentityDiffers, null, []);
            default:
                return new(SettlementOutcomes.PatientMismatch, SettlementCauses.IdentityNotComparable, null, []);
        }

        var candidates = list.Invoices
            .Where(i => i.PerformDate == link.ServiceDate && i.Outpatient && i.Department.Value == link.Department.Value)
            .ToList();
        if (candidates.Count == 0)
        {
            return list.IncomeTruncated
                ? new(SettlementOutcomes.Unavailable, SettlementCauses.IncomeListTruncated, null, [])
                : new(SettlementOutcomes.NotFound, null, null, []);
        }

        var groups = candidates.GroupBy(i => i.Group?.Value is { } g ? "g:" + g : "i:" + i.Number.Value, StringComparer.Ordinal).ToList();
        if (groups.Count >= 2)
        {
            return new(SettlementOutcomes.Ambiguous, SettlementCauses.MultipleInvoiceGroups, groups.Count, []);
        }

        // 9・10. レセコンの受付の一覧で、同じ鍵の受付がちょうど1つか（収納情報は受付の識別子を持たない。14.2 の5の2 の (a)）。
        var visits = await invoker.ListAsync(new ReceiptVisitListQuery(tenant.Required, link.ServiceDate));
        if (visits is not ReceiptVisitListOutcome.Listed listed)
        {
            return new(SettlementOutcomes.Unavailable, SettlementCauses.VisitListUnavailable, null, []);
        }

        var onKey = listed.Items.Count(i => i.Patient.Value == link.Number.Value && i.ServiceDate == link.ServiceDate && i.Department.Value == link.Department.Value);
        if (onKey != 1)
        {
            return new(SettlementOutcomes.Ambiguous, SettlementCauses.ReceiptVisitsNotOne, onKey, []);
        }

        return new(SettlementOutcomes.Found, null, null, [.. groups[0]]);
    }

    /// <summary>14.4 の表の11・12（ZERO の側の読み）。外れたら ambiguous にする。トランザクションの中で呼ぶ。</summary>
    private async Task<SettlementDecision> ZeroSideAsync(EncounterSummary summary, LinkContext link, SettlementDecision decision, CancellationToken ct)
    {
        var count = await SameKeyEncounterCountAsync(summary, link, ct);
        if (count >= 2)
        {
            return new(SettlementOutcomes.Ambiguous, SettlementCauses.MultipleZeroEncounters, count, []);
        }

        await using var command = new NpgsqlCommand("""
            SELECT count(*) FROM billing_link.settlement_confirmed_invoice i
            JOIN billing_link.settlement_confirmation c ON c.tenant_id = i.tenant_id AND c.id = i.confirmation_id
            WHERE i.invoice_number = ANY(@numbers) AND c.encounter_id <> @encounter
            """, Connection, Transaction);
        command.Parameters.AddWithValue("numbers", decision.Invoices.Select(i => i.Number.Value).ToArray());
        command.Parameters.AddWithValue("encounter", summary.EncounterId.Value);
        var used = (long)(await command.ExecuteScalarAsync(ct) ?? 0L);
        return used > 0 ? new(SettlementOutcomes.Ambiguous, SettlementCauses.InvoiceSettledElsewhere, null, []) : decision;
    }

    /// <summary>
    /// ZERO の側で、この受付を含めて同じ鍵（患者番号・診療日・レセコンの診療科）の受付の数（14.4 の表の11）。結び付けの行と、受付の患者のその日の取消でない受付
    /// （診療科の対応で同じ符号になるもの。対応がない診療科の受付は言い切れないので数える）を、受付IDで重ねずに数える。
    /// </summary>
    private async Task<int> SameKeyEncounterCountAsync(EncounterSummary summary, LinkContext link, CancellationToken ct)
    {
        var others = new HashSet<EncounterId>();
        var linked = await db.VisitLinks.AsNoTracking()
            .Where(l => l.EncounterId != summary.EncounterId && l.ExternalPatientNumber == link.Number.Value && l.ServiceDate == link.ServiceDate
                        && l.ReceiptDepartmentCode == link.Department.Value)
            .Select(l => l.EncounterId).ToListAsync(ct);
        others.UnionWith(linked);
        var sameDay = (await encounters.ListOfPatientsOnDateAsync([summary.PatientId], link.ServiceDate, ct))
            .Where(e => e.EncounterId != summary.EncounterId && e.Status != EncounterStatus.Cancelled).ToList();
        if (sameDay.Count > 0)
        {
            var departments = sameDay.Select(e => e.DepartmentId).Distinct().ToList();
            var codes = await db.CurrentDepartmentLinks.AsNoTracking().Where(d => departments.Contains(d.DepartmentId))
                .ToDictionaryAsync(d => d.DepartmentId, d => d.ReceiptDepartmentCode, ct);
            others.UnionWith(sameDay.Where(e => !codes.TryGetValue(e.DepartmentId, out var code) || code == link.Department.Value).Select(e => e.EncounterId));
        }

        return 1 + others.Count;
    }

    private async Task<InquiryRow> InsertInquiryAsync(EncounterSummary summary, LinkContext link, SettlementDecision decision, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        await using (var command = new NpgsqlCommand("""
            INSERT INTO billing_link.settlement_inquiry
              (id, tenant_id, encounter_id, patient_id, visit_link_id, external_patient_number, service_date, receipt_department_code, outcome, cause,
               candidate_count, inquired_by)
            VALUES (@id, @tenant, @encounter, @patient, @link, @number, @date, @department, @outcome, @cause, @count, @by)
            """, Connection, Transaction))
        {
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("tenant", tenant.Required.Value);
            command.Parameters.AddWithValue("encounter", summary.EncounterId.Value);
            command.Parameters.AddWithValue("patient", summary.PatientId.Value);
            command.Parameters.AddWithValue("link", link.LinkId);
            command.Parameters.AddWithValue("number", link.Number.Value);
            command.Parameters.AddWithValue("date", link.ServiceDate);
            command.Parameters.AddWithValue("department", link.Department.Value);
            command.Parameters.AddWithValue("outcome", decision.Outcome);
            command.Parameters.AddWithValue("cause", (object?)decision.Cause ?? DBNull.Value);
            command.Parameters.AddWithValue("count", (object?)decision.CandidateCount ?? DBNull.Value);
            command.Parameters.AddWithValue("by", Staff.Value);
            await command.ExecuteNonQueryAsync(ct);
        }

        // found のときだけ伝票の行を書く（patient_mismatch・ambiguous は、別の患者のものかもしれない金額を残さない）。金額は受け取った値のまま。
        var seq = 0;
        foreach (var invoice in decision.Invoices)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO billing_link.settlement_invoice
                  (tenant_id, inquiry_id, seq, invoice_number, group_invoice_number, billed_amount, paid_amount, unpaid_amount)
                VALUES (@tenant, @inquiry, @seq, @number, @group, @billed, @paid, @unpaid)
                """, Connection, Transaction);
            command.Parameters.AddWithValue("tenant", tenant.Required.Value);
            command.Parameters.AddWithValue("inquiry", id);
            command.Parameters.AddWithValue("seq", ++seq);
            command.Parameters.AddWithValue("number", invoice.Number.Value);
            command.Parameters.AddWithValue("group", (object?)invoice.Group?.Value ?? DBNull.Value);
            command.Parameters.AddWithValue("billed", (object?)invoice.Billed?.Value ?? DBNull.Value);
            command.Parameters.AddWithValue("paid", (object?)invoice.Paid?.Value ?? DBNull.Value);
            command.Parameters.AddWithValue("unpaid", (object?)invoice.Unpaid?.Value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(ct);
        }

        return new InquiryRow(id, summary.EncounterId, summary.PatientId, link.LinkId, link.Number.Value, decision.Outcome);
    }

    /// <summary>
    /// 自動の会計済み（14.4 の6.4）。受付がまだ記録の確定前なら進めず理由を返す。既に会計済みなら何もしない。伝票が同時に別の受付の会計済みに使われていたら、
    /// 会計済みだけを取り消し（セーブポイント）、照会の行は残す。
    /// </summary>
    private async Task<string?> AutoSettleAsync(LockedEncounter locked, EncounterSummary summary, InquiryRow inquiry, SettlementDecision decision, CancellationToken ct)
    {
        switch (locked.Status)
        {
            case EncounterStatus.Accepted or EncounterStatus.InExamination:
                return "encounter-not-finished";
            case EncounterStatus.Settled:
                return "already-settled";
        }

        if (await FindConfirmationAsync(summary.EncounterId, ct) is not null)
        {
            return "already-settled";
        }

        await Transaction.SaveAsync("auto_settle", ct);
        try
        {
            var confirmationId = await InsertConfirmationAsync(summary, inquiry.Id, "automatic", null, decision.Invoices.Select(i => i.Number.Value).ToList(), ct);
            await AdvanceAsync(locked, summary, confirmationId, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await Transaction.RollbackAsync("auto_settle", ct);
            return "invoice-settled-elsewhere";
        }

        await Transaction.ReleaseAsync("auto_settle", ct);
        return null;
    }

    // ======================= 会計済みにする（14.6） =======================

    public async Task<IResult> ConfirmAsync(EncounterId encounterId, JsonElement body, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "patientId", "inquiryId", "idempotencyKey");
        var patient = BillingOperations.ReadPatientId(input);
        var inquiryId = ReadInquiryId(input);
        var key = BillingOperations.ReadKey(input, "idempotencyKey");
        if (input.ErrorResult() is { } invalid || patient is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        // 1. トランザクションの外の読み：受付・照会が見えなければ 404（別の医療機関・別の受付の照会も）。
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var inquiry = await FindInquiryAsync(inquiryId, ct);
        if (inquiry is null || inquiry.Encounter != encounterId)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        if (summary.PatientId != patient.Value)
        {
            return await ContextMismatchAsync(summary, ct);
        }

        await unitOfWork.RollbackAsync(ct);

        // 2. 受付のロック。
        var locked = await progress.LockAsync(encounterId, ct) ?? throw new InvalidOperationException("受付が見えなくなりました。");

        // 3. 二重送信の判定（ロックの後）。
        if (await FindConfirmationAsync(encounterId, ct) is { } existing)
        {
            if (existing.Key == key)
            {
                if (existing.Mode == "manual" && existing.ConfirmedBy == Staff && existing.Inquiry == inquiryId)
                {
                    var status = locked.Status;
                    await unitOfWork.RollbackAsync(ct);
                    return Results.Ok(await ConfirmedJsonAsync(status, existing, ct));
                }

                return await RefuseAsync(summary, KeyReused(), ct);
            }

            var names = await staff.GetDisplayNamesAsync([existing.ConfirmedBy], ct);
            return await RefuseAsync(summary, BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-already-settled", "この受付は既に会計済みです。画面を読み直してください",
                extra: new Dictionary<string, object?>
                {
                    ["confirmedAt"] = existing.ConfirmedAt,
                    ["confirmedBy"] = new { staffId = existing.ConfirmedBy.Value, displayName = names.TryGetValue(existing.ConfirmedBy, out var name) ? name : null },
                    ["mode"] = existing.Mode,
                }), ct);
        }

        if (await KeyUsedElsewhereAsync(key, ct))
        {
            return await RefuseAsync(summary, KeyReused(), ct);
        }

        // 4. 状態による可否（どれも何も書かない）。
        if (await ConfirmRefusalAsync(locked, summary, inquiry, ct) is { } refusal)
        {
            return await RefuseAsync(summary, refusal, ct);
        }

        // 5・6. 会計済みの記録と使った伝票を書き、Reception の公開メソッドで受付を進める。
        var invoices = await InvoiceNumbersAsync(inquiry.Id, ct);
        Guid confirmationId;
        try
        {
            confirmationId = await InsertConfirmationAsync(summary, inquiry.Id, "manual", key, invoices, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // 同時に届いた要求を一意の制約が止めた（索引の名前で見分ける。誤りのログに出さない。visit-flow.md 6.0 と同じ扱い）。
            var problem = ex.ConstraintName switch
            {
                ConfirmedInvoiceIndex => BillingOperations.Problem(StatusCodes.Status409Conflict, "invoice-settled-elsewhere",
                    "この伝票は別の受付の会計済みに使われています。レセコンで確かめてください"),
                ConfirmationEncounterIndex => BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-already-settled", "この受付は既に会計済みです。画面を読み直してください"),
                ConfirmationKeyIndex => KeyReused(),
                _ => null,
            };
            if (problem is null)
            {
                throw;
            }

            return await RefuseAsync(summary, problem, ct);
        }

        await AdvanceAsync(locked, summary, confirmationId, ct);
        await unitOfWork.CommitAsync(ct);

        var confirmation = await FindConfirmationAsync(encounterId, ct) ?? throw new InvalidOperationException("書いた会計済みの記録が見えません。");
        var json = await ConfirmedJsonAsync(EncounterStatus.Settled, confirmation, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(json);
    }

    /// <summary>14.6 の手順4（受付のロックの下）。断るなら 409 を返す。</summary>
    private async Task<IResult?> ConfirmRefusalAsync(LockedEncounter locked, EncounterSummary summary, InquiryRow inquiry, CancellationToken ct)
    {
        switch (locked.Status)
        {
            case EncounterStatus.Cancelled:
                return EncounterCancelled();
            case EncounterStatus.Accepted or EncounterStatus.InExamination:
                return BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-not-finished", "記録が確定していない受付は、会計済みにできません");
            case EncounterStatus.Settled:
                return BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-already-settled", "この受付は既に会計済みです。画面を読み直してください");
        }

        var latest = await LatestInquiryAsync(summary.EncounterId, ct);
        if (latest is null || latest.Id != inquiry.Id)
        {
            return InquiryStale();
        }

        switch (latest.Outcome)
        {
            case SettlementOutcomes.Found:
                break;
            case SettlementOutcomes.PatientMismatch:
                return BillingOperations.Problem(StatusCodes.Status409Conflict, "settlement-patient-mismatch",
                    "照会の結果が受付の患者と一致しないため、会計済みにできません。レセコンで患者を確かめてください");
            default:
                return BillingOperations.Problem(StatusCodes.Status409Conflict, "settlement-not-found",
                    "この受付の伝票を確かめられていないため、会計済みにできません。レセコンで会計を確かめてから照会し直してください");
        }

        var current = await db.CurrentLinks.AsNoTracking().Where(c => c.PatientId == summary.PatientId).Select(c => c.ExternalPatientNumber).SingleOrDefaultAsync(ct);
        if (current != inquiry.ExternalPatientNumber)
        {
            return PatientLinkChanged();
        }

        if ((await snapshots.ReadAsync(summary.EncounterId, ct)).ReceiptVisitCancelled)
        {
            return BillingOperations.Problem(StatusCodes.Status409Conflict, "receipt-visit-cancelled", "照会の後にレセコンの受付を取り消したため、会計済みにできません");
        }

        var link = await db.VisitLinks.AsNoTracking().Where(l => l.EncounterId == summary.EncounterId)
            .Select(l => new { l.Id, l.ExternalPatientNumber, l.ServiceDate, l.ReceiptDepartmentCode }).SingleOrDefaultAsync(ct);
        if (link is null || link.Id != inquiry.VisitLink)
        {
            return NotLinked();
        }

        if (!ExternalPatientNumber.TryParse(link.ExternalPatientNumber, out var number) || !ReceiptDepartmentCode.TryParse(link.ReceiptDepartmentCode, out var department))
        {
            throw new InvalidOperationException("結び付けの患者番号・診療科の形が誤っています。");
        }

        // 照会の後に同じ鍵の別の受付ができた（表の11 を今の値で読み直す）。照会し直すと ambiguous になる。
        if (await SameKeyEncounterCountAsync(summary, new LinkContext(link.Id, number, link.ServiceDate, department), ct) >= 2)
        {
            return InquiryStale();
        }

        return null;
    }

    private async Task<Guid> InsertConfirmationAsync(EncounterSummary summary, Guid inquiry, string mode, Guid? key, IReadOnlyList<string> invoices, CancellationToken ct)
    {
        if (invoices.Count == 0)
        {
            throw new InvalidOperationException("found の照会に伝票の行がありません。");
        }

        var id = Guid.CreateVersion7();
        await using (var command = new NpgsqlCommand("""
            INSERT INTO billing_link.settlement_confirmation (id, tenant_id, encounter_id, patient_id, inquiry_id, mode, idempotency_key, confirmed_by)
            VALUES (@id, @tenant, @encounter, @patient, @inquiry, @mode, @key, @by)
            """, Connection, Transaction))
        {
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("tenant", tenant.Required.Value);
            command.Parameters.AddWithValue("encounter", summary.EncounterId.Value);
            command.Parameters.AddWithValue("patient", summary.PatientId.Value);
            command.Parameters.AddWithValue("inquiry", inquiry);
            command.Parameters.AddWithValue("mode", mode);
            command.Parameters.AddWithValue("key", (object?)key ?? DBNull.Value);
            command.Parameters.AddWithValue("by", Staff.Value);
            await command.ExecuteNonQueryAsync(ct);
        }

        foreach (var number in invoices)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO billing_link.settlement_confirmed_invoice (tenant_id, confirmation_id, invoice_number) VALUES (@tenant, @confirmation, @number)
                """, Connection, Transaction);
            command.Parameters.AddWithValue("tenant", tenant.Required.Value);
            command.Parameters.AddWithValue("confirmation", id);
            command.Parameters.AddWithValue("number", number);
            await command.ExecuteNonQueryAsync(ct);
        }

        return id;
    }

    /// <summary>14.6 の手順6・7：Reception の公開メソッドで受付を会計済みに進め、監査を積む。</summary>
    private async Task AdvanceAsync(LockedEncounter locked, EncounterSummary summary, Guid confirmationId, CancellationToken ct)
    {
        var result = await progress.SettlementConfirmedAsync(locked, confirmationId, EncounterTransitionActor.Staff(Staff), ct);
        if (result == EncounterTransitionResult.Cancelled)
        {
            throw new InvalidOperationException("ロックの下で取消を確かめた受付が、会計済みの遷移で取消と答えました。");
        }

        recorder.Record(new AuditEvent(AuditAction.BillingLinkSettlementConfirmed, AuditOutcome.Succeeded)
        {
            Patient = summary.PatientId,
            Target = new AuditTarget(AuditTargetType.SettlementConfirmation, AuditTargetId.From(confirmationId)),
        });
    }

    private async Task<object> ConfirmedJsonAsync(EncounterStatus status, ConfirmationRow confirmation, CancellationToken ct)
    {
        var names = await staff.GetDisplayNamesAsync([confirmation.ConfirmedBy], ct);
        return new
        {
            status = StatusCode(status),
            confirmation = new
            {
                confirmedAt = confirmation.ConfirmedAt,
                confirmedBy = new { staffId = confirmation.ConfirmedBy.Value, displayName = names.TryGetValue(confirmation.ConfirmedBy, out var name) ? name : null },
                mode = confirmation.Mode,
            },
        };
    }

    // ======================= 読みの口（14.9） =======================

    public async Task<IResult> ViewAsync(EncounterId encounterId, CancellationToken ct)
    {
        var summary = await encounters.GetAsync(encounterId, ct);
        if (summary is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var view = await ReadViewAsync(summary, ct);
        recorder.Record(new AuditEvent(AuditAction.BillingLinkSettlementViewed, AuditOutcome.Succeeded)
        {
            Patient = summary.PatientId,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(encounterId.Value)),
        });
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { settlement = view });
    }

    /// <summary>受付の最新の照会と会計済みの記録を、14.9 の <c>settlement</c> の形にする。金額は「取得できた」を値と別の項目で返す（null を 0 円と読ませない）。合計は作らない。</summary>
    private async Task<object> ReadViewAsync(EncounterSummary summary, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var latest = await LatestInquiryAsync(summary.EncounterId, ct);
        var confirmation = await FindConfirmationAsync(summary.EncounterId, ct);
        var linked = await db.VisitLinks.AsNoTracking().AnyAsync(l => l.EncounterId == summary.EncounterId, ct);
        var canOperate = user.StaffId is { } me && await staff.CanStaffPerformAsync(me, Operation.BillingOperate, ct);
        IReadOnlyList<object> invoices = latest is { Outcome: SettlementOutcomes.Found } ? await InvoiceLinesAsync(latest.Id, ct) : [];
        var staffIds = new List<StaffId>();
        if (latest is not null)
        {
            staffIds.Add(latest.InquiredBy);
        }

        if (confirmation is not null)
        {
            staffIds.Add(confirmation.ConfirmedBy);
        }

        var names = staffIds.Count == 0 ? new Dictionary<StaffId, string>() : await staff.GetDisplayNamesAsync(staffIds, ct);
        object Who(StaffId id) => new { staffId = id.Value, displayName = names.TryGetValue(id, out var name) ? name : null };

        var actions = new List<string>();
        if (canOperate && summary.Status != EncounterStatus.Cancelled && linked)
        {
            actions.Add("inquire");
            if (confirmation is null && latest is { Outcome: SettlementOutcomes.Found }
                && summary.Status is EncounterStatus.ExaminationFinished or EncounterStatus.AwaitingBilling)
            {
                actions.Add("confirm");
            }
        }

        return new
        {
            state = latest?.Outcome ?? "none",
            inquiryId = latest?.Id,
            inquiredAt = latest?.InquiredAt,
            inquiredBy = latest is null ? null : Who(latest.InquiredBy),
            cause = latest?.Cause,
            candidateCount = latest?.CandidateCount,
            invoices,
            confirmation = confirmation is null
                ? null
                : new { confirmedAt = confirmation.ConfirmedAt, confirmedBy = Who(confirmation.ConfirmedBy), mode = confirmation.Mode },
            allowedActions = actions,
        };
    }

    private async Task<IReadOnlyList<object>> InvoiceLinesAsync(Guid inquiry, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT invoice_number, group_invoice_number, billed_amount, paid_amount, unpaid_amount
            FROM billing_link.settlement_invoice WHERE inquiry_id = @inquiry ORDER BY seq
            """, Connection, Transaction);
        command.Parameters.AddWithValue("inquiry", inquiry);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var lines = new List<object>();
        while (await reader.ReadAsync(ct))
        {
            static object Amount(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? new { obtained = false, yen = (long?)null } : new { obtained = true, yen = (long?)r.GetInt64(i) };
            lines.Add(new
            {
                invoiceNumber = reader.GetString(0),
                groupInvoiceNumber = reader.IsDBNull(1) ? null : reader.GetString(1),
                billed = Amount(reader, 2),
                paid = Amount(reader, 3),
                unpaid = Amount(reader, 4),
            });
        }

        return lines;
    }

    // ======================= 読み書きの部品 =======================

    private async Task<InquiryRow?> FindInquiryAsync(Guid id, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT id, encounter_id, patient_id, visit_link_id, external_patient_number, outcome FROM billing_link.settlement_inquiry WHERE id = @id
            """, Connection, Transaction);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new InquiryRow(reader.GetGuid(0), EncounterId.From(reader.GetGuid(1)), PatientId.From(reader.GetGuid(2)), reader.GetGuid(3), reader.GetString(4), reader.GetString(5))
            : null;
    }

    private async Task<LatestInquiry?> LatestInquiryAsync(EncounterId encounter, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT id, outcome, cause, candidate_count, inquired_at, inquired_by FROM billing_link.settlement_inquiry
            WHERE encounter_id = @encounter ORDER BY seq DESC LIMIT 1
            """, Connection, Transaction);
        command.Parameters.AddWithValue("encounter", encounter.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new LatestInquiry(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.GetFieldValue<DateTimeOffset>(4), StaffId.From(reader.GetGuid(5)))
            : null;
    }

    private async Task<ConfirmationRow?> FindConfirmationAsync(EncounterId encounter, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT id, inquiry_id, mode, idempotency_key, confirmed_at, confirmed_by FROM billing_link.settlement_confirmation WHERE encounter_id = @encounter
            """, Connection, Transaction);
        command.Parameters.AddWithValue("encounter", encounter.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new ConfirmationRow(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetGuid(3),
                reader.GetFieldValue<DateTimeOffset>(4), StaffId.From(reader.GetGuid(5)))
            : null;
    }

    private async Task<bool> KeyUsedElsewhereAsync(Guid key, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM billing_link.settlement_confirmation WHERE idempotency_key = @key)", Connection, Transaction);
        command.Parameters.AddWithValue("key", key);
        return (bool)(await command.ExecuteScalarAsync(ct) ?? false);
    }

    private async Task<IReadOnlyList<string>> InvoiceNumbersAsync(Guid inquiry, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT invoice_number FROM billing_link.settlement_invoice WHERE inquiry_id = @inquiry ORDER BY seq", Connection, Transaction);
        command.Parameters.AddWithValue("inquiry", inquiry);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var numbers = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            numbers.Add(reader.GetString(0));
        }

        return numbers;
    }

    private static Guid ReadInquiryId(RequestBody input)
    {
        if (Guid.TryParse(input.String("inquiryId", "照会の指定が正しくありません"), out var id) && id != Guid.Empty)
        {
            return id;
        }

        input.Errors["inquiryId"] = ["照会の指定が正しくありません"];
        return Guid.Empty;
    }

    // ======================= 断り方 =======================

    /// <summary>本文の患者が受付の患者と違う（共通の【患者の照合】）。部品を呼ばず何も書かず、拒否の記録と監査（denied）を残す。</summary>
    private async Task<IResult> ContextMismatchAsync(EncounterSummary summary, CancellationToken ct)
    {
        await RecordDenialAsync(summary, "billing_link.settlement_context_mismatch");
        return BillingOperations.ContextMismatch();
    }

    /// <summary>会計済みの要求を断る（14.6 の表の「拒否の記録」）。開いていたトランザクションを捨て、新しいトランザクションで拒否の記録と監査（denied）を残す。</summary>
    private async Task<IResult> RefuseAsync(EncounterSummary summary, IResult problem, CancellationToken ct)
    {
        _ = ct;
        await RecordDenialAsync(summary, "billing_link.settlement_refused");
        return problem;
    }

    private async Task RecordDenialAsync(EncounterSummary summary, string operationCode)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await unitOfWork.RollbackAsync(timeout.Token);
        await unitOfWork.BeginAsync(timeout.Token);
        await denials.RecordAsync(operationCode, timeout.Token);
        recorder.Record(new AuditEvent(AuditAction.BillingLinkSettlementConfirmed, AuditOutcome.Denied)
        {
            Patient = summary.PatientId,
            Target = new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(summary.EncounterId.Value)),
        });
        await unitOfWork.CommitAsync(timeout.Token);
    }

    private static IResult EncounterCancelled() => BillingOperations.Problem(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消された受付です");

    private static IResult NotLinked() => BillingOperations.Problem(StatusCodes.Status409Conflict, "receipt-visit-not-linked",
        "この受付はレセコンの受付と結び付いていないため、会計の結果を照会できません。来院の送信か結び付けを先に済ませてください");

    private static IResult PatientLinkChanged() => BillingOperations.Problem(StatusCodes.Status409Conflict, "patient-link-changed",
        "受付の結び付けの後に、患者のレセコンの患者番号の対応が変わりました。対応を確かめてください");

    private static IResult InquiryStale() => BillingOperations.Problem(StatusCodes.Status409Conflict, "settlement-inquiry-stale",
        "この照会の後に受付の状況が変わりました。照会し直してください");

    private static IResult KeyReused() => BillingOperations.Problem(StatusCodes.Status409Conflict, "idempotency-key-reused", "この要求は既に別の操作で使われています");

    private static string StatusCode(EncounterStatus status) => status switch
    {
        EncounterStatus.Accepted => "accepted",
        EncounterStatus.InExamination => "in_examination",
        EncounterStatus.ExaminationFinished => "examination_finished",
        EncounterStatus.AwaitingBilling => "awaiting_billing",
        EncounterStatus.Settled => "settled",
        EncounterStatus.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    private async Task<IResult> RollbackAsync(IResult result, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        return result;
    }

    private sealed record LinkContext(Guid LinkId, ExternalPatientNumber Number, DateOnly ServiceDate, ReceiptDepartmentCode Department);

    private sealed record SettlementDecision(string Outcome, string? Cause, int? CandidateCount, IReadOnlyList<ReceiptInvoice> Invoices);

    private sealed record InquiryRow(Guid Id, EncounterId Encounter, PatientId Patient, Guid VisitLink, string ExternalPatientNumber, string Outcome);

    private sealed record LatestInquiry(Guid Id, string Outcome, string? Cause, int? CandidateCount, DateTimeOffset InquiredAt, StaffId InquiredBy);

    private sealed record ConfirmationRow(Guid Id, Guid Inquiry, string Mode, Guid? Key, DateTimeOffset ConfirmedAt, StaffId ConfirmedBy);
}
