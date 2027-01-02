using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 会計連携のエンドポイント（#246、docs/specs/visit-flow.md 7.3節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の患者・受付・送信の ID が、存在しない ID と同じ応答）は、
// BillingLink/Issue246BillingLinkAcceptanceTests.cs の ISO_ の試験が実際に要求を送って確かめる。
// ResourceIds のキー：patient（Bの患者）、encounter（Bの受付）、submission（Bの送信）。

internal sealed class GetReceiptSystemLinkCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/receipt-system-link";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{b.ResourceIds["patient"]}/receipt-system-link", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/receipt-system-link", ct);
}

internal sealed class LinkReceiptSystemCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/{patientId}/receipt-system-link";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{b.ResourceIds["patient"]}/receipt-system-link", Body, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{Guid.NewGuid()}/receipt-system-link", Body, ct);

    private static object Body => new { externalPatientNumber = "ZQ0001Y", confirmedPatientNumber = "1" };
}

internal sealed class SubmitBillingCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/billing-submissions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/billing-submissions", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/billing-submissions", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { idempotencyKey = Guid.NewGuid(), patientId = patient };
}

internal sealed class GetBillingLedgerCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/billing-submissions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/billing-submissions", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/billing-submissions", ct);
}

internal sealed class InquireBillingCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing-submissions/{submissionId}/inquiries";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{b.ResourceIds["submission"]}/inquiries", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{Guid.NewGuid()}/inquiries", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    internal static object Body(Guid patient, Guid encounter) => new { attemptKey = Guid.NewGuid(), patientId = patient, encounterId = encounter };
}

internal sealed class ResendBillingCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing-submissions/{submissionId}/resends";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{b.ResourceIds["submission"]}/resends", InquireBillingCase.Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{Guid.NewGuid()}/resends", InquireBillingCase.Body(Guid.NewGuid(), Guid.NewGuid()), ct);
}

// 中途データ（#430、docs/specs/billing-medical-data.md 6.1・6.6）。分離そのものの確かめは BillingLink/Issue430SendTests.cs の
// Another_clinic_cannot_send_or_preview_… と Issue430InquiryTests.cs の MD07_another_clinic_marking_inquiring_or_resending_… が実際に要求を送って確かめる。

internal sealed class SubmitMedicalDataCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/medical-data-submissions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/medical-data-submissions", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/medical-data-submissions", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { idempotencyKey = Guid.NewGuid(), patientId = patient };
}

internal sealed class PreviewMedicalDataCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/medical-data-preview";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/medical-data-preview", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/medical-data-preview", ct);
}

internal sealed class RetryAwaitingBillingMarkCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing-submissions/{submissionId}/awaiting-billing-marks";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{b.ResourceIds["submission"]}/awaiting-billing-marks", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{Guid.NewGuid()}/awaiting-billing-marks", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { patientId = patient, encounterId = encounter };
}

// 医師・診療科の対応表（#427、docs/specs/billing-link-m3.md 6.1）。一覧は ID を取らない（自分の医療機関の対応だけを返す）。
// 対応づけは本文に職員・診療科の ID を取る。別の医療機関の職員・診療科は、存在しない ID と同じ 400 になる
// （BillingLink/Issue427LinkApiTests.cs の HZ106_a_staff_who_is_not_an_active_physician_… と REQ703_the_lists_show_only_the_own_clinic_… が確かめる）。

internal sealed class ListPhysicianLinksCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/billing/physician-links";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/billing/physician-links", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class LinkPhysicianCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing/physician-links";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/billing/physician-links", new { staffId = b.ResourceIds["physician"], receiptPhysicianCode = "D0901" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/billing/physician-links", new { staffId = Guid.NewGuid(), receiptPhysicianCode = "D0901" }, ct);
}

internal sealed class ListDepartmentLinksCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/billing/department-links";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/billing/department-links", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class LinkDepartmentCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing/department-links";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/billing/department-links", new { departmentId = b.ResourceIds["department"], receiptDepartmentCode = "91" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/billing/department-links", new { departmentId = Guid.NewGuid(), receiptDepartmentCode = "91" }, ct);
}

// 対応づけの画面の一覧（#1641）。ID を取らず、自分の医療機関の診療科・医師だけを返す（別の医療機関が出ないことは BillingLink/Issue1641MappingTests.cs）。
internal sealed class ListBillingMappingsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/billing/mappings";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/billing/mappings", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// 会計連携の設定の今の値（#429、billing-link-m3-ui.md 10節の6）。ID を取らず、自分の医療機関の値だけを返す。
internal sealed class GetBillingSettingsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/billing/settings";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/billing/settings", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

// レセコンの受付の一覧・結び付け・作る（#429、docs/specs/billing-link-m3.md 6.4）。一覧は ID を取らない（自分の医療機関の受付・患者だけを返す。
// BillingLink/Issue429LinkTests.cs の AC4_the_list_of_one_clinic_does_not_show_… が確かめる）。結び付けは受付の ID を取り、別の医療機関の受付は
// 存在しない受付と同じ 404（AC4_a_link_to_an_encounter_of_another_clinic_is_404_…）。作るは本文に患者の ID を取り、別の医療機関の患者は 404。

internal sealed class ListReceiptVisitsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/billing/receipt-visits";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/billing/receipt-visits?date=2026-12-09&patientId={b.ResourceIds["patient"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/billing/receipt-visits?date=2026-12-09&patientId={Guid.NewGuid()}", ct);
}

internal sealed class LinkReceiptVisitCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/receipt-visit-link";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/receipt-visit-link", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/receipt-visit-link", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { patientId = patient, serviceDate = "2026-12-09", externalVisitRef = "20261209-00001", identityConfirmed = true };
}

internal sealed class CreateFromReceiptVisitCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing/receipt-visits/encounters";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/billing/receipt-visits/encounters", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/billing/receipt-visits/encounters", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new
    {
        requestId = Guid.NewGuid(), serviceDate = "2026-12-09", externalVisitRef = "20261209-00001", patientId = patient,
        attendingPhysician = Guid.NewGuid(), visitKind = "first", identityConfirmed = true,
    };
}

// 送った後の訂正（#431、docs/specs/billing-link-m3.md 12.4〜12.6）。別の医療機関の送信・受付は、存在しない ID と同じ 404。
// 分離そのものは BillingLink/Issue431AuthorizationAndLogTests.cs の M3B25_another_clinic_gets_404_… が実際に要求を送って確かめる。

internal sealed class DeleteMedicalDataCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing-submissions/{submissionId}/deletions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{b.ResourceIds["submission"]}/deletions", Body(b.ResourceIds["patient"], b.ResourceIds["encounter"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/billing-submissions/{Guid.NewGuid()}/deletions", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    private static object Body(Guid patient, Guid encounter) => new { patientId = patient, encounterId = encounter, idempotencyKey = Guid.NewGuid() };
}

internal sealed class RecordManualResolutionCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/billing-manual-resolutions";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/billing-manual-resolutions", Body(b.ResourceIds["patient"], b.ResourceIds["submission"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/billing-manual-resolutions", Body(Guid.NewGuid(), Guid.NewGuid()), ct);

    // 見た内容の印（#1327）は形だけのもの：受付が見えないことの 404 が、本文の確かめより先に返る
    private static object Body(Guid patient, Guid submission) =>
        new
        {
            patientId = patient, kind = "fixed_at_receipt", submissionId = submission, idempotencyKey = Guid.NewGuid(),
            expectedCorrectionContentsVersion = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        };
}

internal sealed class CancelReceiptVisitCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/receipt-visit-cancellations";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/receipt-visit-cancellations", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/receipt-visit-cancellations", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { patientId = patient, reason = "架空の理由", idempotencyKey = Guid.NewGuid() };
}

// 台帳とレセコンの照合（#432、docs/specs/billing-link-m3.md 13.5）。実行は ID を取らず、自分の医療機関の台帳とレセコンの受付だけを比べる
// （BillingLink/Issue432RecordAndGuardTests.cs の AC2_a_run_in_another_clinic_never_shows_this_clinics_visits が確かめる）。
// 結果の取り出しは実行の ID を取り、別の医療機関の実行は存在しない ID と同じ 404（AC5_a_result_is_not_readable_from_another_clinic_and_a_run_id_there_is_404）。

internal sealed class RunReconciliationCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/billing/reconciliations";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync("/api/billing/reconciliations", new { serviceDate = "2026-12-09" }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class GetReconciliationCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/billing/reconciliations/{runId}";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/billing/reconciliations/{b.ResourceIds["reconciliationRun"]}", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/billing/reconciliations/{Guid.NewGuid()}", ct);
}

// 会計の結果の照会と「会計済み」（#542、docs/specs/billing-link-m3.md 14.4〜14.6）。別の医療機関の受付・照会は、存在しない ID と同じ 404。
// 分離そのものは BillingLink/Issue542AuthorizationAndLogTests.cs の AC1_another_clinics_encounter_and_inquiry_are_404_and_nothing_is_written_or_sent と
// AC1_another_clinics_result_never_appears_in_this_clinics_view が実際に要求を送って確かめる。

internal sealed class InquireSettlementCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/settlement-inquiries";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/settlement-inquiries", new { patientId = b.ResourceIds["patient"] }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/settlement-inquiries", new { patientId = Guid.NewGuid() }, ct);
}

internal sealed class ConfirmSettlementCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/settlement-confirmations";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{b.ResourceIds["encounter"]}/settlement-confirmations", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/encounters/{Guid.NewGuid()}/settlement-confirmations", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { patientId = patient, inquiryId = Guid.NewGuid(), idempotencyKey = Guid.NewGuid() };
}

internal sealed class GetSettlementCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/encounters/{encounterId}/settlement";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{b.ResourceIds["encounter"]}/settlement", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/encounters/{Guid.NewGuid()}/settlement", ct);
}

// 保険の組合せ番号の対応（#611、docs/specs/insurance.md 9節）。別の医療機関の患者は、存在しない患者と同じ 404。確かめ待ちの一覧は ID を取らず、自分の医療機関の行だけを返す。
// 分離そのものは BillingLink/Issue611SafetyTests.cs の REQ703_another_clinic_cannot_read_write_or_see_in_the_review_list_this_clinics_combination_links が実際に要求を送って確かめる。

internal sealed class ListInsuranceCombinationLinksCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/patients/{patientId}/insurance-combination-links";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{b.ResourceIds["patient"]}/insurance-combination-links", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.GetAsync($"/api/patients/{Guid.NewGuid()}/insurance-combination-links", ct);
}

internal sealed class LinkInsuranceCombinationCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/{patientId}/insurance-combination-links";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{b.ResourceIds["patient"]}/insurance-combination-links", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{Guid.NewGuid()}/insurance-combination-links", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new
    {
        patientId = patient, combinationNumber = "7421",
        members = new[] { new { position = 0, insuranceId = Guid.NewGuid(), insuranceVersionId = Guid.NewGuid() } },
    };
}

internal sealed class RemoveInsuranceCombinationLinkCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/patients/{patientId}/insurance-combination-links/{linkId}/removal";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{b.ResourceIds["patient"]}/insurance-combination-links/{Guid.NewGuid()}/removal", Body(b.ResourceIds["patient"]), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        clientOfA.PostAsJsonAsync($"/api/patients/{Guid.NewGuid()}/insurance-combination-links/{Guid.NewGuid()}/removal", Body(Guid.NewGuid()), ct);

    private static object Body(Guid patient) => new { patientId = patient, reason = "架空の理由" };
}

internal sealed class ListInsuranceLinkReviewsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/billing/insurance-link-reviews";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/billing/insurance-link-reviews", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

/// <summary>レセコンの患者番号の重なりの一覧（#1636、orca-adapter.md 4.4）。引数がないので、ほかの医療機関の患者が混ざらないことは Issue1636ReviewsTests が確かめる。</summary>
internal sealed class ListPatientLinkReviewsCase : ITenantIsolationCase
{
    public string Method => "GET";

    public string RoutePattern => "/api/billing/patient-link-reviews";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        clientOfA.GetAsync("/api/billing/patient-link-reviews", ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}
