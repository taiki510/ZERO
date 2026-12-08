using System.Net;
using System.Reflection;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #430（BL-4）の受入試験：警告つき受理（来院の送信と中途データの送信。設計メモ billing-medical-data.md 6.3・6.5。MD-09）と、
/// receipt_system の「会計待ち」の印（6.6。MD-11）。受入条件5・6、REQ-502 の2・4。
/// 受付一覧の絞り込み（REQ-502 の4）は画面で行うので、ここでは受付一覧の行と画面B の口（GET …/billing-submissions）が、
/// 警告つき受理を受理と別の値で返すことまでを見る。絞り込みの画面の試験は画面設計の後（範囲外）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue430WarningAndMarkTests : Issue430Base
{
    private readonly CallCounter _calls = new();

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => _calls.Forward;

    private async Task<Ready> FaultReadyAsync(string owner, string? fault)
    {
        var s = await SetUpReceptionAsync();
        if (owner == ReceiptSystemOwner) await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var number = fault is null ? NewNumber() : FaultNumber(s.Tenant.Id, fault, today);
        return await ReadyAsync(owner, setup: s, number: number);
    }

    private static Visit AsVisit(Ready r) => new(r.S, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0);

    // ======================= 警告つき受理（MD-09） =======================

    [Theory]
    [Trait("Req", "REQ-502-2")]
    [Trait("Req", "REQ-502-4")]
    [InlineData("zero")]
    [InlineData("receipt_system")]
    public async Task MD09_a_medical_data_accepted_with_a_warning_is_accepted_with_warning_with_the_code_and_not_the_same_value_as_accepted(string owner)
    {
        var r = await FaultReadyAsync(owner, "MedicalDataAcceptedWithWarning");

        var sent = await SendMdOkAsync(r);

        Assert.Equal("accepted_with_warning", Status(sent));
        Assert.False(string.IsNullOrEmpty((string?)sent["warningCode"]));
        var ledger = Assert.Single(await MdLedgerAsync(SubmissionIdOf(sent)));
        Assert.Equal("accepted_with_warning", ledger.Outcome);
        Assert.Equal((string?)sent["warningCode"], ledger.Code); // 警告の符号を error_code に。文言は残さない
        Assert.NotNull(ledger.DataRef);
        Assert.Equal("accepted_with_warning", await ListedMdStatusAsync(r.S.Clerk, r.EncounterId));
        var screen = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("accepted_with_warning", (string?)screen["status"]);
        Assert.Equal((string?)sent["warningCode"], (string?)screen["warningCode"]);

        // 照会・送り直しは受理と同じく受けない
        await AssertStatusAsync(await InquireAsync(r.S.Clerk, SubmissionIdOf(sent), r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "inquiry-not-needed");
        await AssertStatusAsync(await ResendAsync(r.S.Clerk, SubmissionIdOf(sent), r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "already-accepted");
        // 中途データの受理で結び付けは増えない
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-502-2")]
    [Trait("Req", "REQ-502-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD09_a_visit_accepted_with_a_warning_is_accepted_with_warning_makes_the_visit_link_and_the_medical_data_can_be_sent()
    {
        var s = await SetUpReceptionAsync();
        var number = FaultNumber(s.Tenant.Id, "VisitAcceptedWithWarning", await DbTodayAsync());
        var r = await ReadyAsync(setup: s, number: number, link: false);

        var visit = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);

        Assert.Equal("accepted_with_warning", Status(visit));
        Assert.False(string.IsNullOrEmpty((string?)visit["warningCode"]));
        var row = RowOf(await ListAsync(s.Clerk), r.EncounterId)!;
        Assert.Equal("accepted_with_warning", (string?)row["billing"]!["status"]);
        Assert.Equal("accepted_with_warning", (string?)(await GetBillingOkAsync(s.Clerk, r.EncounterId))["state"]!["status"]);
        var link = await VisitLinkRowAsync(r.EncounterId);
        Assert.NotNull(link);
        Assert.Equal("zero", (string?)link!["owner"]);
        Assert.NotNull(link["source_attempt_id"]);
        Assert.Equal("visit_registration", (string?)await ScalarAdminAsync(
            "SELECT source_attempt_kind FROM billing_link.visit_link WHERE encounter_id = @e", ("e", Guid.Parse(r.EncounterId))));

        // 来院の警告つき受理は照会・送り直しを受けない
        await AssertStatusAsync(await InquireAsync(s.Clerk, SubmissionIdOf(visit), r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "inquiry-not-needed");
        await AssertStatusAsync(await ResendAsync(s.Clerk, SubmissionIdOf(visit), r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "already-accepted");

        // 結び付けがあるので中途データを送れる。受付一覧は来院と中途データの状態を別に返す（まとめない）
        Assert.Equal("accepted", Status(await SendMdOkAsync(r)));
        row = RowOf(await ListAsync(s.Clerk), r.EncounterId)!;
        Assert.Equal("accepted_with_warning", (string?)row["billing"]!["status"]);
        Assert.Equal("accepted", (string?)MedicalDataOf(row)!["status"]);
    }

    [Fact]
    [Trait("Req", "REQ-502-4")]
    public async Task MD09_an_encounter_without_medical_data_shows_not_submitted_in_the_list_and_the_screen()
    {
        var r = await ReadyAsync();
        Assert.Equal("not_submitted", await ListedMdStatusAsync(r.S.Clerk, r.EncounterId));
        Assert.Equal("not_submitted", (string?)(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId))["status"]);
    }

    // ======================= 「会計待ち」の印（MD-11） =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD11_in_a_receipt_system_clinic_an_accepted_medical_data_marks_the_linked_receipt_visit_once_and_records_it()
    {
        var r = await ReadyAsync(ReceiptSystemOwner);
        var visitRef = (string)(await VisitLinkRowAsync(r.EncounterId))!["external_visit_ref"]!;

        var sent = await SendMdOkAsync(r);

        Assert.Equal("accepted", Status(sent));
        Assert.Equal("marked", (string?)sent["awaitingBillingMark"]);
        Assert.Equal(1, Md().Marks(r.S.Tenant.Id));
        var mark = Assert.Single(Md().MarkValues(r.S.Tenant.Id));
        Assert.Contains(visitRef, mark); // 結び付けたレセコンの受付に付ける
        Assert.Contains(r.Number, mark);
        Assert.Equal("marked", (string?)await ScalarAdminAsync(
            "SELECT m.outcome FROM billing_link.awaiting_billing_mark m JOIN billing_link.submission s ON s.tenant_id = m.tenant_id AND s.id = m.submission_id AND s.visit_link_id = m.visit_link_id WHERE s.encounter_id = @e",
            ("e", Guid.Parse(r.EncounterId))));
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    public async Task MD11_in_a_zero_clinic_no_awaiting_billing_mark_is_made_and_the_retry_is_409_not_applicable()
    {
        var r = await ReadyAsync();
        var sent = await SendMdOkAsync(r);

        Assert.Equal("accepted", Status(sent));
        Assert.Equal(0, Md().Marks(r.S.Tenant.Id));
        Assert.Equal(0, _calls["MarkAwaitingBillingAsync"]);
        Assert.NotEqual("marked", (string?)sent["awaitingBillingMark"]);
        await AssertStatusAsync(await MarkAsync(r.S.Clerk, SubmissionIdOf(sent), r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "awaiting-billing-mark-not-applicable");
        // 来院の送信の行にも付けない
        await AssertStatusAsync(await MarkAsync(r.S.Clerk, r.VisitSubmissionId!, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "awaiting-billing-mark-not-applicable");
        Assert.Equal(0, Md().Marks(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    public async Task MD11_when_the_mark_fails_the_medical_data_stays_accepted_shows_failed_and_the_retry_marks_it()
    {
        var r = await FaultReadyAsync(ReceiptSystemOwner, "AwaitingBillingMarkUnknown");

        var sent = await SendMdOkAsync(r);
        Assert.Equal("accepted", Status(sent));
        Assert.Equal("failed", (string?)sent["awaitingBillingMark"]);
        Assert.Equal("failed", (string?)(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId))["awaitingBillingMark"]);

        var audits = await CountAuditAsync(r.S.Tenant, "billing_link.awaiting_billing_mark_tried", r.PatientId);
        var retried = await StateAsync(await MarkAsync(r.S.Clerk, SubmissionIdOf(sent), r.PatientId, r.EncounterId), HttpStatusCode.OK);
        Assert.Equal("accepted", Status(retried));
        Assert.Equal("marked", (string?)retried["awaitingBillingMark"]);
        Assert.Equal(2, await AdminCountAsync("SELECT count(*) FROM billing_link.awaiting_billing_mark WHERE tenant_id = @t", ("t", r.S.Tenant.Id)));
        Assert.Equal(audits + 1, await CountAuditAsync(r.S.Tenant, "billing_link.awaiting_billing_mark_tried", r.PatientId)); // 付け直しの試みごとに監査（6.6）
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD11_a_mark_retry_whose_body_patient_or_encounter_is_not_the_submission_one_is_409_and_the_adapter_is_not_called()
    {
        var r = await FaultReadyAsync(ReceiptSystemOwner, "AwaitingBillingMarkUnknown");
        var other = await ReadyAsync(ReceiptSystemOwner, setup: r.S, masters: r.M, person: 2);
        var sent = await SendMdOkAsync(r);
        var marks = _calls["MarkAwaitingBillingAsync"];
        var rows = await AdminCountAsync("SELECT count(*) FROM billing_link.awaiting_billing_mark WHERE tenant_id = @t", ("t", r.S.Tenant.Id));

        await AssertStatusAsync(await MarkAsync(r.S.Clerk, SubmissionIdOf(sent), other.PatientId, r.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");
        await AssertStatusAsync(await MarkAsync(r.S.Clerk, SubmissionIdOf(sent), r.PatientId, other.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");

        Assert.Equal(marks, _calls["MarkAwaitingBillingAsync"]);
        Assert.Equal(rows, await AdminCountAsync("SELECT count(*) FROM billing_link.awaiting_billing_mark WHERE tenant_id = @t", ("t", r.S.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    public async Task MD11_a_medical_data_accepted_with_a_warning_in_a_receipt_system_clinic_is_also_marked()
    {
        var r = await FaultReadyAsync(ReceiptSystemOwner, "MedicalDataAcceptedWithWarning");
        var sent = await SendMdOkAsync(r);
        Assert.Equal("accepted_with_warning", Status(sent));
        Assert.Equal(1, Md().Marks(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    public async Task MD11_an_inquiry_found_in_a_receipt_system_clinic_also_marks_and_an_unknown_one_does_not()
    {
        var r = await FaultReadyAsync(ReceiptSystemOwner, "MedicalDataStoredThenTimeout");
        var sent = await SendMdOkAsync(r);
        Assert.Equal("unknown", Status(sent));
        Assert.Equal(0, Md().Marks(r.S.Tenant.Id)); // 不明では付けない
        await AssertStatusAsync(await MarkAsync(r.S.Clerk, SubmissionIdOf(sent), r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "awaiting-billing-mark-not-applicable");

        Assert.Equal("accepted", Status(await InquireOkAsync(r.S.Clerk, AsVisit(r), SubmissionIdOf(sent))));
        Assert.Equal(1, Md().Marks(r.S.Tenant.Id));
    }
}