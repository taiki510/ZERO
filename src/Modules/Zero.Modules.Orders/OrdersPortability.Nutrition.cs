using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>
/// 栄養指導の依頼の5表（tenant-export.md 20.11、#733。#537 の表が範囲の外のまま先に main に入ったので、検査と同じ形の版で入れる）。
/// 取り込みでは、20.11 の (V)(A)・時点の職種・(O) を確かめる順で確かめてから、依頼 → 版 → 下書き → 受け付け → 取消の順に入れる。
/// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（患者・依頼の文字・ID）は出さない（20.8）。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    private const int NutritionSince = OrdersPortability.NutritionRequestSinceFormatVersion;

    internal static readonly PortableItemType NutritionRequest = new("orders.nutrition_request", "orders/nutrition_request.ndjson",
        ["id", "patientId", "encounterId", "author", "createdAt", "createRequestId"], SinceFormatVersion: NutritionSince);

    internal static readonly PortableItemType NutritionDraft = new("orders.nutrition_request_draft", "orders/nutrition_request_draft.ndjson",
    [
        "nutritionRequestId", "versionNumber", "patientId", "author", "purpose", "requestedGuidance", "cautions", "revision", "lastDraftedAt", "finalizedVersionId",
        "discardedAt", "discardedBy",
    ], SinceFormatVersion: NutritionSince);

    internal static readonly PortableItemType NutritionVersion = new("orders.nutrition_request_version", "orders/nutrition_request_version.ndjson",
    [
        "id", "nutritionRequestId", "patientId", "versionNumber", "supersedesVersionId", "correctionReason", "purpose", "requestedGuidance", "cautions", "author",
        "finalizedBy", "finalizedAt", "finalizedFromRevision", "finalizeRequestId", "patientDemographicsVersion",
    ], SinceFormatVersion: NutritionSince);

    internal static readonly PortableItemType NutritionCancellation = new("orders.nutrition_request_cancellation", "orders/nutrition_request_cancellation.ndjson",
    [
        "nutritionRequestId", "patientId", "author", "cancelledVersionId", "cancelledVersionNumber", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId",
    ], SinceFormatVersion: NutritionSince);

    internal static readonly PortableItemType NutritionAcceptance = new("orders.nutrition_request_acceptance", "orders/nutrition_request_acceptance.ndjson",
        ["nutritionRequestId", "patientId", "acceptedVersionId", "acceptedBy", "acceptedAt", "acceptRequestId"], SinceFormatVersion: NutritionSince);

    /// <summary>受け付けた後に取消した依頼の、管理栄養士の取消の確かめ（#538、nutrition-records.md 5.5・10節）。</summary>
    internal static readonly PortableItemType NutritionCancellationAck = new("orders.nutrition_request_cancellation_ack", "orders/nutrition_request_cancellation_ack.ndjson",
        ["nutritionRequestId", "patientId", "ackedBy", "ackedAt", "ackRequestId"], SinceFormatVersion: Zero.Modules.Records.RecordsPortability.NutritionSinceFormatVersion);

    /// <summary>自由記述の欄の上限（lab-orders-and-nutrition-requests.md 6.7。入口と同じ）。</summary>
    private const int NutritionTextMax = 1000;

    /// <summary>取消・訂正の理由の上限（入口・DB の CHECK と同じ）。</summary>
    private const int NutritionReasonMax = 500;

    // ---- 書き出し（20.11） ----

    private async Task ExportNutritionAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, NutritionRequest, """
            SELECT id, patient_id, encounter_id, author, created_at, create_request_id FROM orders.nutrition_request WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, NutritionDraft, """
            SELECT nutrition_request_id, version_number, patient_id, author, purpose, requested_guidance, cautions, revision, last_drafted_at, finalized_version_id,
                   discarded_at, discarded_by
            FROM orders.nutrition_request_draft WHERE tenant_id = @tenant ORDER BY nutrition_request_id, version_number
            """, cancellationToken);
        await Write(writer, NutritionVersion, """
            SELECT id, nutrition_request_id, patient_id, version_number, supersedes_version_id, correction_reason, purpose, requested_guidance, cautions, author,
                   finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version
            FROM orders.nutrition_request_version WHERE tenant_id = @tenant ORDER BY nutrition_request_id, version_number
            """, cancellationToken);
        await Write(writer, NutritionCancellation, """
            SELECT nutrition_request_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id
            FROM orders.nutrition_request_cancellation WHERE tenant_id = @tenant ORDER BY nutrition_request_id
            """, cancellationToken);
        await Write(writer, NutritionAcceptance, """
            SELECT nutrition_request_id, patient_id, accepted_version_id, accepted_by, accepted_at, accept_request_id
            FROM orders.nutrition_request_acceptance WHERE tenant_id = @tenant ORDER BY nutrition_request_id
            """, cancellationToken);
        await Write(writer, NutritionCancellationAck, """
            SELECT nutrition_request_id, patient_id, acked_by, acked_at, ack_request_id
            FROM orders.nutrition_request_cancellation_ack WHERE tenant_id = @tenant ORDER BY nutrition_request_id
            """, cancellationToken);
    }

    // ---- 取り込み（20.11） ----

    private sealed record NrRequestIn(PortableRow Row, NutritionRequestId Id, PatientId Patient, EncounterId Encounter, StaffId Author, DateTime CreatedAt, Guid RequestId);

    private sealed record NrDraftIn(PortableRow Row, NutritionRequestId Request, int Number, StaffId Author, string Purpose, string Guidance, string Cautions,
        int Revision, DateTime LastDraftedAt, NutritionRequestVersionId? Finalized, DateTime? DiscardedAt, StaffId? DiscardedBy);

    private sealed record NrVersionIn(PortableRow Row, NutritionRequestVersionId Id, NutritionRequestId Request, int Number, NutritionRequestVersionId? Supersedes,
        string? CorrectionReason, string Purpose, string Guidance, string Cautions, StaffId Author, StaffId FinalizedBy, DateTime FinalizedAt, int FromRevision,
        Guid RequestId, int Demographics);

    private sealed record NrCancellationIn(PortableRow Row, NutritionRequestId Request, StaffId Author, NutritionRequestVersionId Version, int VersionNumber, string Cause,
        string Reason, StaffId CancelledBy, DateTime CancelledAt, Guid RequestId);

    private sealed record NrAcceptanceIn(PortableRow Row, NutritionRequestId Request, NutritionRequestVersionId Version, StaffId AcceptedBy, DateTime AcceptedAt,
        Guid RequestId);

    private async Task ImportNutritionAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        // 古い版（版15以下）の書き出しには依頼がない（0件として読む）。受け付けていない依頼が知らせなく消えないよう、いつも知らせる（20.11 の古い版。HZ-512）。
        if (FormatVersionOf(reader) < NutritionSince)
        {
            _notices.Add(new PortableNotice(NutritionRequest.Name, null, OrdersPortability.NutritionRequestNotInExportRule));
            return;
        }

        // ---- 行を型に読む（形の誤り、(V) 値の形、ファイルの中の参照） ----
        var requests = new Dictionary<NutritionRequestId, NrRequestIn>();
        var requestList = new List<NrRequestIn>();
        foreach (var row in reader.Rows(NutritionRequest))
        {
            var request = new NrRequestIn(row, row.Id<NutritionRequestId>("id"), row.Id<PatientId>("patientId"), row.Id<EncounterId>("encounterId"),
                row.Id<StaffId>("author"), row.Timestamp("createdAt"), row.Uuid("createRequestId"));
            if (!requests.TryAdd(request.Id, request))
            {
                throw row.Violation("id", "value.duplicate");
            }

            requestList.Add(request);
        }

        NrRequestIn RequestOf(PortableRow row)
        {
            var id = row.Id<NutritionRequestId>("nutritionRequestId");
            var request = requests.TryGetValue(id, out var found) ? found : throw row.Violation("nutritionRequestId", "reference.missing");
            // 子の行の患者は依頼の患者（DB の複合の外部キーも守る。行の番号つきで先に確かめる）。
            return row.Id<PatientId>("patientId") == request.Patient ? request : throw row.Violation("patientId", "reference.patient_mismatch");
        }

        var versions = new Dictionary<NutritionRequestVersionId, NrVersionIn>();
        var versionList = new List<NrVersionIn>();
        foreach (var row in reader.Rows(NutritionVersion))
        {
            var request = RequestOf(row);
            var number = row.Number32("versionNumber");
            if (number < 1)
            {
                throw row.Violation("versionNumber", "value.out_of_range");
            }

            // 依頼には訂正の流れがない（3.5）が、版の表は処方と同じ訂正の列と CHECK を持つ。版2以降は、指す下書きがないことで (O) が拒む（下書きは版1だけ）。
            var supersedes = row.NullableId<NutritionRequestVersionId>("supersedesVersionId");
            if ((number == 1) != (supersedes is null))
            {
                throw row.Violation("supersedesVersionId", "value.invalid");
            }

            var correctionReason = row.NullableText("correctionReason");
            if ((number == 1) != (correctionReason is null) || (correctionReason is not null && !IsNutritionReason(correctionReason)))
            {
                throw row.Violation("correctionReason", "value.invalid");
            }

            var purpose = NutritionText(row, "purpose", required: true);
            var guidance = NutritionText(row, "requestedGuidance", required: false);
            var cautions = NutritionText(row, "cautions", required: false);
            var fromRevision = row.Number32("finalizedFromRevision");
            if (fromRevision < 1)
            {
                throw row.Violation("finalizedFromRevision", "value.out_of_range");
            }

            var version = new NrVersionIn(row, row.Id<NutritionRequestVersionId>("id"), request.Id, number, supersedes, correctionReason, purpose, guidance, cautions,
                row.Id<StaffId>("author"), row.Id<StaffId>("finalizedBy"), row.Timestamp("finalizedAt"), fromRevision, row.Uuid("finalizeRequestId"),
                row.Number32("patientDemographicsVersion"));
            if (!versions.TryAdd(version.Id, version))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (versionList.Any(v => v.Request == version.Request && v.Number == version.Number))
            {
                throw row.Violation("versionNumber", "value.duplicate");
            }

            versionList.Add(version);
        }

        // 置き換える版は、同じ依頼の版（DB の外部キー (版, 依頼) と同じ）。
        foreach (var version in versionList.Where(v => v.Supersedes is { } s && (!versions.TryGetValue(s, out var sv) || sv.Request != v.Request)))
        {
            throw version.Row.Violation("supersedesVersionId", "reference.missing");
        }

        var drafts = new List<NrDraftIn>();
        foreach (var row in reader.Rows(NutritionDraft))
        {
            var request = RequestOf(row);
            // 下書きは版1だけ（DB の CHECK (version_number = 1)。訂正の下書きはない）。
            if (row.Number32("versionNumber") != 1)
            {
                throw row.Violation("versionNumber", "value.out_of_range");
            }

            var purpose = NutritionText(row, "purpose", required: false);
            var guidance = NutritionText(row, "requestedGuidance", required: false);
            var cautions = NutritionText(row, "cautions", required: false);
            var revision = row.Number32("revision");
            if (revision < 1)
            {
                throw row.Violation("revision", "value.out_of_range");
            }

            var finalized = row.NullableId<NutritionRequestVersionId>("finalizedVersionId");
            if (finalized is { } f && (!versions.TryGetValue(f, out var fv) || fv.Request != request.Id))
            {
                throw row.Violation("finalizedVersionId", "reference.missing");
            }

            var discardedAt = row.NullableTimestamp("discardedAt");
            var discardedBy = row.NullableId<StaffId>("discardedBy");
            if ((discardedAt is null) != (discardedBy is null) || (finalized is not null && discardedAt is not null))
            {
                throw row.Violation("discardedAt", "value.invalid");
            }

            if (drafts.Any(d => d.Request == request.Id))
            {
                throw row.Violation("nutritionRequestId", "value.duplicate");
            }

            drafts.Add(new NrDraftIn(row, request.Id, 1, row.Id<StaffId>("author"), purpose, guidance, cautions, revision, row.Timestamp("lastDraftedAt"), finalized,
                discardedAt, discardedBy));
        }

        var cancellations = new Dictionary<NutritionRequestId, NrCancellationIn>();
        foreach (var row in reader.Rows(NutritionCancellation))
        {
            var request = RequestOf(row);
            var cancelledVersion = row.Id<NutritionRequestVersionId>("cancelledVersionId");
            if (!versions.TryGetValue(cancelledVersion, out var cv) || cv.Request != request.Id)
            {
                throw row.Violation("cancelledVersionId", "reference.missing");
            }

            var cause = row.Text("cause");
            if (cause is not ("mixup" or "other"))
            {
                throw row.Violation("cause", "value.invalid");
            }

            var reason = row.Text("reason");
            if (!IsNutritionReason(reason))
            {
                throw row.Violation("reason", "value.invalid");
            }

            var cancellation = new NrCancellationIn(row, request.Id, row.Id<StaffId>("author"), cancelledVersion, row.Number32("cancelledVersionNumber"), cause, reason,
                row.Id<StaffId>("cancelledBy"), row.Timestamp("cancelledAt"), row.Uuid("cancelRequestId"));
            if (!cancellations.TryAdd(request.Id, cancellation))
            {
                throw row.Violation("nutritionRequestId", "value.duplicate");
            }
        }

        var acceptances = new Dictionary<NutritionRequestId, NrAcceptanceIn>();
        foreach (var row in reader.Rows(NutritionAcceptance))
        {
            var request = RequestOf(row);
            // 受け付けた版は、同じ依頼の版（DB の外部キー (版, 依頼) と (版, 患者) と同じ）。
            var acceptedVersion = row.Id<NutritionRequestVersionId>("acceptedVersionId");
            if (!versions.TryGetValue(acceptedVersion, out var av) || av.Request != request.Id)
            {
                throw row.Violation("acceptedVersionId", "reference.missing");
            }

            var acceptance = new NrAcceptanceIn(row, request.Id, acceptedVersion, row.Id<StaffId>("acceptedBy"), row.Timestamp("acceptedAt"), row.Uuid("acceptRequestId"));
            if (!acceptances.TryAdd(request.Id, acceptance))
            {
                throw row.Violation("nutritionRequestId", "value.duplicate");
            }
        }

        // 取消の確かめ（#538、nutrition-records.md 5.5・10節）：受け付けてから取消した依頼だけ。行の患者は依頼の患者。
        var cancellationAcks = new Dictionary<NutritionRequestId, PortableRow>();
        foreach (var row in reader.Rows(NutritionCancellationAck))
        {
            var request = RequestOf(row);
            if (!cancellations.ContainsKey(request.Id) || !acceptances.ContainsKey(request.Id))
            {
                throw row.Violation("nutritionRequestId", "reference.missing");
            }

            if (!cancellationAcks.TryAdd(request.Id, row))
            {
                throw row.Violation("nutritionRequestId", "value.duplicate");
            }
        }

        if (requestList.Count == 0)
        {
            await CheckNutritionRecordLinksAsync(requests, acceptances, cancellations, cancellationToken);
            return;
        }

        // ---- 確かめに使う事実をまとめて引く（受付・患者の基本情報の版・職員） ----
        var encounters = await encounterCheck.GetAsync(requestList.Select(r => r.Encounter).Distinct().ToList(), cancellationToken);
        var demographicsChecks = await patientCheck.CheckDemographicsAsync(versionList
            .Select(v => (requests[v.Request].Patient, v.Demographics, new DateTimeOffset(v.FinalizedAt, TimeSpan.Zero))).ToList(), cancellationToken);

        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        void Staff(PortableRow row, string field, StaffId staff, DateTime at, Operation? operation) =>
            staffUses.Add((row, field, new PortableStaffUse(staff, new DateTimeOffset(at, TimeSpan.Zero), operation)));

        // 確かめる順（20.11）のファイルの順：依頼 → 下書き → 版 → 取消 → 受け付け。
        foreach (var request in requestList)
        {
            Staff(request.Row, "author", request.Author, request.CreatedAt, Operation.NutritionRequestConfirm);
        }

        foreach (var draft in drafts)
        {
            Staff(draft.Row, "author", draft.Author, draft.LastDraftedAt, null);
            if (draft.DiscardedBy is { } by)
            {
                Staff(draft.Row, "discardedBy", by, draft.DiscardedAt!.Value, Operation.NutritionRequestConfirm);
            }
        }

        foreach (var version in versionList)
        {
            Staff(version.Row, "author", version.Author, version.FinalizedAt, null);
            Staff(version.Row, "finalizedBy", version.FinalizedBy, version.FinalizedAt, Operation.NutritionRequestConfirm);
        }

        foreach (var cancellation in cancellations.Values)
        {
            Staff(cancellation.Row, "author", cancellation.Author, cancellation.CancelledAt, null);
            Staff(cancellation.Row, "cancelledBy", cancellation.CancelledBy, cancellation.CancelledAt, Operation.NutritionRequestConfirm);
        }

        // 受け付けは管理栄養士の操作（record.nutrition.write。医師・看護師は見るだけ。6.9）。
        foreach (var acceptance in acceptances.Values)
        {
            Staff(acceptance.Row, "acceptedBy", acceptance.AcceptedBy, acceptance.AcceptedAt, Operation.NutritionRecordWrite);
        }

        // 取消の確かめも管理栄養士の操作（record.nutrition.write。nutrition-records.md 10節の「時点の職種」）。
        foreach (var row in cancellationAcks.Values)
        {
            Staff(row, "ackedBy", row.Id<StaffId>("ackedBy"), row.Timestamp("ackedAt"), Operation.NutritionRecordWrite);
        }

        var staffResults = await staffCheck.CheckRowsAsync(staffUses, PortableStaffChecks.RoleNotHeld, cancellationToken);
        var staffOf = new Dictionary<(PortableRow Row, string Field), PortableStaffCheckResult>();
        for (var i = 0; i < staffUses.Count; i++)
        {
            staffOf[(staffUses[i].Row, staffUses[i].Field)] = staffResults[i];
        }

        void StaffExists(PortableRow row, params string[] fields)
        {
            foreach (var field in fields)
            {
                if (staffOf.TryGetValue((row, field), out var result) && result == PortableStaffCheckResult.Missing)
                {
                    throw row.Violation(field, "reference.missing");
                }
            }
        }

        // ---- (A) モジュールをまたぐ参照の実在と組み合わせ（ファイルの順に、各ファイルの行の順で） ----
        foreach (var request in requestList)
        {
            if (!encounters.TryGetValue(request.Encounter, out var facts))
            {
                throw request.Row.Violation("encounterId", "reference.missing");
            }

            if (facts.Patient != request.Patient)
            {
                throw request.Row.Violation("patientId", "reference.patient_mismatch");
            }

            StaffExists(request.Row, "author");
        }

        foreach (var draft in drafts)
        {
            StaffExists(draft.Row, "author", "discardedBy");
        }

        for (var i = 0; i < versionList.Count; i++)
        {
            var version = versionList[i];
            if (demographicsChecks[i] != PortableDemographicsCheckResult.Ok)
            {
                throw version.Row.Violation("patientDemographicsVersion",
                    demographicsChecks[i] == PortableDemographicsCheckResult.Missing ? "reference.missing" : "orders.demographics_after_finalized");
            }

            StaffExists(version.Row, "author", "finalizedBy");
        }

        foreach (var cancellation in cancellations.Values)
        {
            StaffExists(cancellation.Row, "author", "cancelledBy");
        }

        foreach (var acceptance in acceptances.Values)
        {
            StaffExists(acceptance.Row, "acceptedBy");
        }

        foreach (var row in cancellationAcks.Values)
        {
            StaffExists(row, "ackedBy");
        }

        // ---- 時点の職種（同じ順。行の中では上で足した項目の順） ----
        foreach (var (row, field, _) in staffUses.Where(u => staffOf[(u.Row, u.Field)] != PortableStaffCheckResult.Ok))
        {
            throw row.Violation(field, "role.not_held_at_time");
        }

        // ---- (O) 依頼の下書き・版・取消・受け付け ----
        foreach (var draft in drafts)
        {
            var author = requests[draft.Request].Author;
            if (draft.Author != author)
            {
                throw draft.Row.Violation("author", "orders.writer_not_author");
            }

            // 下書きを破棄できるのは依頼の作成者だけ（DiscardAsync の not-order-author。DB に discarded_by を縛る制約はない）。
            if (draft.DiscardedBy is { } by && by != author)
            {
                throw draft.Row.Violation("discardedBy", "orders.writer_not_author");
            }
        }

        foreach (var version in versionList)
        {
            var author = requests[version.Request].Author;
            if (version.Author != author)
            {
                throw version.Row.Violation("author", "orders.writer_not_author");
            }

            if (version.FinalizedBy != author)
            {
                throw version.Row.Violation("finalizedBy", "orders.writer_not_author");
            }
        }

        foreach (var cancellation in cancellations.Values)
        {
            var author = requests[cancellation.Request].Author;
            if (cancellation.Author != author)
            {
                throw cancellation.Row.Violation("author", "orders.writer_not_author");
            }

            if (cancellation.CancelledBy != author)
            {
                throw cancellation.Row.Violation("cancelledBy", "orders.writer_not_author");
            }
        }

        // 取り消した受付で依頼を作れず、生きている依頼（開いた下書き、または取り消していない確定した版）のある受付は取り消せない（6.5）。
        foreach (var request in requestList.Where(r => encounters[r.Encounter].Cancelled))
        {
            var openDraft = drafts.Any(d => d.Request == request.Id && d.Finalized is null && d.DiscardedAt is null);
            var liveVersion = versionList.Any(v => v.Request == request.Id) && !cancellations.ContainsKey(request.Id);
            if (openDraft || liveVersion)
            {
                throw request.Row.Violation("encounterId", OrdersPortability.NutritionRequestOnCancelledEncounterRule);
            }
        }

        // 診察終了の後の受付に、開いた下書きはない（処方・検査の指示と同じ符号）。
        foreach (var draft in drafts.Where(d => d.Finalized is null && d.DiscardedAt is null))
        {
            if (FinishedStatuses.Contains(encounters[requests[draft.Request].Encounter].Status, StringComparer.Ordinal))
            {
                throw draft.Row.Violation("finalizedVersionId", "orders.open_draft_on_finished_encounter");
            }
        }

        // 版は下書きを確定して作る：その版を指す下書きがちょうど1つ（下書きは依頼ごとに版1の1つだけなので、版2以降と、下書きが開いたままの版はここで止まる）。
        // 版の文字・revision・版の番号は、確定した時の下書きの値。
        foreach (var version in versionList)
        {
            var pointing = drafts.Where(d => d.Finalized == version.Id).ToList();
            if (pointing.Count != 1)
            {
                throw version.Row.Violation("id", "orders.version_without_draft");
            }

            var draft = pointing[0];
            var differs = draft.Purpose != version.Purpose ? "purpose"
                : draft.Guidance != version.Guidance ? "requestedGuidance"
                : draft.Cautions != version.Cautions ? "cautions"
                : draft.Revision != version.FromRevision ? "finalizedFromRevision"
                : draft.Number != version.Number ? "versionNumber"
                : null;
            if (differs is not null)
            {
                throw version.Row.Violation(differs, "orders.version_differs_from_draft");
            }
        }

        // 取消は今の確定版を指す。
        foreach (var cancellation in cancellations.Values)
        {
            var latest = versionList.Where(v => v.Request == cancellation.Request).MaxBy(v => v.Number);
            if (latest is null || latest.Id != cancellation.Version || latest.Number != cancellation.VersionNumber)
            {
                throw cancellation.Row.Violation("cancelledVersionId", "orders.cancellation_not_latest");
            }
        }

        // 時刻の前後：版・取消・受け付けは依頼の後。取消・受け付けは指す版の確定の後（版の ID は確定の応答でしか分からない）。下書きの破棄は最後の保存の後。
        // 受け付けと取消の前後は確かめない（別のトランザクションの開始の時刻どうしで、正しい操作でも前後が逆に記録されうる。20.5 の「確かめないもの」と同じ理由）。
        foreach (var version in versionList.Where(v => v.FinalizedAt < requests[v.Request].CreatedAt))
        {
            throw version.Row.Violation("finalizedAt", TimeOutOfOrderRule);
        }

        foreach (var cancellation in cancellations.Values.Where(c => c.CancelledAt < requests[c.Request].CreatedAt || c.CancelledAt < versions[c.Version].FinalizedAt))
        {
            throw cancellation.Row.Violation("cancelledAt", TimeOutOfOrderRule);
        }

        foreach (var acceptance in acceptances.Values.Where(a => a.AcceptedAt < requests[a.Request].CreatedAt || a.AcceptedAt < versions[a.Version].FinalizedAt))
        {
            throw acceptance.Row.Violation("acceptedAt", TimeOutOfOrderRule);
        }

        foreach (var draft in drafts.Where(d => d.DiscardedAt is { } at && at < d.LastDraftedAt))
        {
            throw draft.Row.Violation("discardedAt", TimeOutOfOrderRule);
        }

        // 取消の確かめは、取消と受け付けの後。
        foreach (var (requestId, row) in cancellationAcks)
        {
            var ackedAt = row.Timestamp("ackedAt");
            if (ackedAt < cancellations[requestId].CancelledAt || ackedAt < acceptances[requestId].AcceptedAt)
            {
                throw row.Violation("ackedAt", TimeOutOfOrderRule);
            }
        }

        // 栄養指導の記録との結び付き（#538、nutrition-records.md 10節の (A)(O)）。Records の取り込みが入れた記録を、公開の読みで照らす。
        await CheckNutritionRecordLinksAsync(requests, acceptances, cancellations, cancellationToken);

        // ---- 入れる：依頼ごとに、依頼 → 版（番号の順）→ 下書き（最後の状態の行をそのまま。版を指すので版の後）→ 受け付け → 取消 ----
        foreach (var request in requestList)
        {
            await Exec("""
                INSERT INTO orders.nutrition_request (id, tenant_id, patient_id, encounter_id, author, created_at, create_request_id)
                VALUES (@id, @tenant, @patient, @encounter, @author, @at, @request)
                """, cancellationToken, ("id", request.Id.Value), ("patient", request.Patient.Value), ("encounter", request.Encounter.Value),
                ("author", request.Author.Value), ("at", request.CreatedAt), ("request", request.RequestId));

            foreach (var version in versionList.Where(v => v.Request == request.Id).OrderBy(v => v.Number))
            {
                await Exec("""
                    INSERT INTO orders.nutrition_request_version (id, tenant_id, nutrition_request_id, patient_id, version_number, supersedes_version_id, correction_reason,
                        purpose, requested_guidance, cautions, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version)
                    VALUES (@id, @tenant, @request, @patient, @number, @supersedes, @correction, @purpose, @guidance, @cautions, @author, @by, @at, @revision, @finalize,
                        @demographics)
                    """, cancellationToken, ("id", version.Id.Value), ("request", request.Id.Value), ("patient", request.Patient.Value), ("number", version.Number),
                    ("supersedes", version.Supersedes?.Value), ("correction", version.CorrectionReason), ("purpose", version.Purpose), ("guidance", version.Guidance),
                    ("cautions", version.Cautions), ("author", version.Author.Value), ("by", version.FinalizedBy.Value), ("at", version.FinalizedAt),
                    ("revision", version.FromRevision), ("finalize", version.RequestId), ("demographics", version.Demographics));
            }

            foreach (var draft in drafts.Where(d => d.Request == request.Id))
            {
                await Exec("""
                    INSERT INTO orders.nutrition_request_draft (tenant_id, nutrition_request_id, version_number, patient_id, author, purpose, requested_guidance, cautions,
                        revision, last_drafted_at, finalized_version_id, discarded_at, discarded_by)
                    VALUES (@tenant, @request, @number, @patient, @author, @purpose, @guidance, @cautions, @revision, @drafted, @finalized, @discardedAt, @discardedBy)
                    """, cancellationToken, ("request", request.Id.Value), ("number", draft.Number), ("patient", request.Patient.Value), ("author", draft.Author.Value),
                    ("purpose", draft.Purpose), ("guidance", draft.Guidance), ("cautions", draft.Cautions), ("revision", draft.Revision), ("drafted", draft.LastDraftedAt),
                    ("finalized", draft.Finalized?.Value), ("discardedAt", draft.DiscardedAt), ("discardedBy", draft.DiscardedBy?.Value));
            }

            if (acceptances.TryGetValue(request.Id, out var acceptance))
            {
                await Exec("""
                    INSERT INTO orders.nutrition_request_acceptance (tenant_id, nutrition_request_id, patient_id, accepted_version_id, accepted_by, accepted_at, accept_request_id)
                    VALUES (@tenant, @request, @patient, @version, @by, @at, @accept)
                    """, cancellationToken, ("request", request.Id.Value), ("patient", request.Patient.Value), ("version", acceptance.Version.Value),
                    ("by", acceptance.AcceptedBy.Value), ("at", acceptance.AcceptedAt), ("accept", acceptance.RequestId));
            }

            if (cancellations.TryGetValue(request.Id, out var cancellation))
            {
                await Exec("""
                    INSERT INTO orders.nutrition_request_cancellation (tenant_id, nutrition_request_id, patient_id, author, cancelled_version_id, cancelled_version_number,
                        cause, reason, cancelled_by, cancelled_at, cancel_request_id)
                    VALUES (@tenant, @request, @patient, @author, @version, @number, @cause, @reason, @by, @at, @cancel)
                    """, cancellationToken, ("request", request.Id.Value), ("patient", request.Patient.Value), ("author", cancellation.Author.Value),
                    ("version", cancellation.Version.Value), ("number", cancellation.VersionNumber), ("cause", cancellation.Cause), ("reason", cancellation.Reason),
                    ("by", cancellation.CancelledBy.Value), ("at", cancellation.CancelledAt), ("cancel", cancellation.RequestId));
            }

            if (cancellationAcks.TryGetValue(request.Id, out var ack))
            {
                await Exec("""
                    INSERT INTO orders.nutrition_request_cancellation_ack (tenant_id, nutrition_request_id, patient_id, acked_by, acked_at, ack_request_id)
                    VALUES (@tenant, @request, @patient, @by, @at, @ack)
                    """, cancellationToken, ("request", request.Id.Value), ("patient", request.Patient.Value), ("by", ack.Uuid("ackedBy")),
                    ("at", ack.Timestamp("ackedAt")), ("ack", ack.Uuid("ackRequestId")));
            }
        }
    }

    /// <summary>
    /// 栄養指導の記録と依頼の結び付き（nutrition-records.md 10節の (A)(O)）：記録の依頼は書き出しの中にあり、依頼の患者は記録の患者と同じ、依頼の作成者は
    /// 記録の依頼した医師と同じ、記録の作成の時点で依頼を受け付けてあり、依頼の受付の診療日は記録の受付の診療日以前。取消した依頼に生きている記録はない。
    /// 記録の行は Records のファイルにあるので、拒む理由はその ID を出さずに、記録のファイルと規則の符号で示す（20.8）。
    /// </summary>
    private async Task CheckNutritionRecordLinksAsync(
        IReadOnlyDictionary<NutritionRequestId, NrRequestIn> requests, IReadOnlyDictionary<NutritionRequestId, NrAcceptanceIn> acceptances,
        IReadOnlyDictionary<NutritionRequestId, NrCancellationIn> cancellations, CancellationToken cancellationToken)
    {
        var links = await nutritionRecordLinks.ListAsync(cancellationToken);
        if (links.Count == 0)
        {
            return;
        }

        static PortableImportException Refuse(string rule) => new("records/clinical_record.ndjson", null, "nutritionRequestId", rule);
        var encounterFacts = await encounterCheck.GetAsync(
            links.Select(l => l.Encounter).Concat(requests.Values.Select(r => r.Encounter)).Distinct().ToList(), cancellationToken);
        foreach (var link in links)
        {
            var id = NutritionRequestId.From(link.Request.Value);
            if (!requests.TryGetValue(id, out var request))
            {
                throw Refuse("orders.nutrition_record_request_missing");
            }

            if (request.Patient != link.Patient)
            {
                throw Refuse("orders.nutrition_record_request_patient_mismatch");
            }

            if (request.Author != link.RequestedBy)
            {
                throw Refuse("orders.nutrition_record_requester_mismatch");
            }

            // 受け付けの時刻と記録の作成の時刻は別々のトランザクションの now() だが、作成は、ロックの下で読み直した受け付けの時刻が自分の now() より後なら
            // 新しいトランザクションでやり直す（nutrition-records.md 6.1 の手順5。PR #926 のコード M1）ので、正しい操作で作ったデータでは逆にならない。
            if (!acceptances.TryGetValue(id, out var acceptance) || new DateTimeOffset(acceptance.AcceptedAt, TimeSpan.Zero) > link.CreatedAt)
            {
                throw Refuse("orders.nutrition_record_before_acceptance");
            }

            if (!encounterFacts.TryGetValue(request.Encounter, out var requestEncounter) || !encounterFacts.TryGetValue(link.Encounter, out var recordEncounter)
                || requestEncounter.ServiceDate > recordEncounter.ServiceDate)
            {
                throw Refuse("orders.nutrition_record_before_request");
            }

            if (link.Live && cancellations.ContainsKey(id))
            {
                throw request.Row.Violation("id", "orders.nutrition_request_cancelled_with_live_record");
            }
        }
    }

    /// <summary>
    /// 依頼の自由記述の欄（目的・指導してほしいこと・注意点）を読み、入口（6.7。<see cref="NutritionRequestsEndpoints.IsAcceptableText"/>）と同じ関数で確かめる。
    /// 版の目的は空白だけでない（DB の CHECK と入口の確定の決まり。<see cref="NutritionRequestsEndpoints.HasPurpose"/>）。通らなければ value.invalid。
    /// </summary>
    private static string NutritionText(PortableRow row, string field, bool required)
    {
        string text;
        try
        {
            text = row.Text(field);
        }
        catch (PortableImportException ex) when (ex.Rule == "value.not_text")
        {
            throw row.Violation(field, "value.invalid");
        }

        return NutritionRequestsEndpoints.IsAcceptableText(text, NutritionTextMax) && (!required || NutritionRequestsEndpoints.HasPurpose(text))
            ? text
            : throw row.Violation(field, "value.invalid");
    }

    /// <summary>取消（と訂正）の理由：入口の取消と同じ判定（空白だけでない、500文字まで、改行・タブ・CR のほかの制御文字なし）。</summary>
    private static bool IsNutritionReason(string reason) =>
        NutritionRequestsEndpoints.HasPurpose(reason) && NutritionRequestsEndpoints.IsAcceptableText(reason, NutritionReasonMax);
}
