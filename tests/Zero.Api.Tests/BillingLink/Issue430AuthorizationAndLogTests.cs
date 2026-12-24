using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #430（BL-4）の受入試験：権限（設計メモ billing-medical-data.md 6.1・6.2・6.6。MD-14）と、ログ・監査に明細の中身と相手の識別子を出さないこと（MD-15）。
/// 送信・照会・送り直し・印の付け直しは billing.operate、下見は billing.operate.view（REQ-701 の表：医師・看護師は閲覧だけ、管理栄養士・管理者はどちらもなし）。
/// 403 は拒否の記録を残し、部品を呼ばず、何も書かない。
/// </summary>
public sealed class Issue430AuthorizationAndLogTests : Issue430Base
{
    private readonly CallCounter _calls = new();

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => _calls.Forward;

    private int AdapterCalls => _calls["SubmitMedicalDataAsync"] + _calls["FindMedicalDataAsync"] + _calls["MarkAwaitingBillingAsync"] + _calls["DeleteMedicalDataAsync"];

    [Theory]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Physician, true)]
    [InlineData(Role.Nurse, true)]
    [InlineData(Role.Dietitian, false)]
    [InlineData(Role.Admin, false)]
    public async Task MD14_staff_without_billing_operate_get_403_on_send_inquiry_resend_and_mark_and_the_preview_follows_billing_operate_view(Role role, bool canView)
    {
        // 照会・送り直し・印の付け直しの相手にする送信は、印が失敗した受理（付け直しを受ける状態）と、不明（照会・送り直しを受ける状態）
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var marked = await ReadyAsync(ReceiptSystemOwner, setup: s, number: FaultNumber(s.Tenant.Id, "AwaitingBillingMarkUnknown", today));
        var markedId = SubmissionIdOf(await SendMdOkAsync(marked));
        var lost = await ReadyAsync(ReceiptSystemOwner, setup: s, masters: marked.M, person: 2, number: FaultNumber(s.Tenant.Id, "MedicalDataLostTimeout", today));
        var lostId = SubmissionIdOf(await SendMdOkAsync(lost));
        var fresh = await ReadyAsync(ReceiptSystemOwner, setup: s, masters: marked.M, person: 3);

        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);
        var before = await MdWrittenAsync(s.Tenant);
        var calls = AdapterCalls;
        var denials = await DenialsAsync(s.Tenant, "billing.operate");

        Assert.Equal(HttpStatusCode.Forbidden, (await SendMdAsync(user, fresh.EncounterId, fresh.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await InquireAsync(user, lostId, lost.PatientId, lost.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ResendAsync(user, lostId, lost.PatientId, lost.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MarkAsync(user, markedId, marked.PatientId, marked.EncounterId)).StatusCode);
        var preview = await PreviewAsync(user, fresh.EncounterId);
        Assert.Equal(canView ? HttpStatusCode.OK : HttpStatusCode.Forbidden, preview.StatusCode);
        if (!canView) Assert.DoesNotContain(DrugAName, await preview.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        Assert.Equal(before, await MdWrittenAsync(s.Tenant));
        Assert.Equal(calls, AdapterCalls);
        Assert.Equal(denials + 4, await DenialsAsync(s.Tenant, "billing.operate"));
        if (!canView) Assert.True(await DenialsAsync(s.Tenant, "billing.operate.view") >= 1);
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task MD14_unauthenticated_requests_are_401_and_a_send_without_the_forgery_token_is_400()
    {
        var r = await ReadyAsync();
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendMdAsync(anonymous, r.EncounterId, r.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PreviewAsync(anonymous, r.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await MarkAsync(anonymous, r.VisitSubmissionId!, r.PatientId, r.EncounterId)).StatusCode);

        var noToken = await r.S.Clerk.SendAsync(HttpMethod.Post, MdPath(r.EncounterId),
            new JsonObject
            {
                ["patientId"] = r.PatientId, ["idempotencyKey"] = Guid.NewGuid().ToString(),
                ["expectedContentsVersion"] = await CurrentContentsVersionAsync(r.S.Clerk, r.EncounterId), // 「印がない」の 400（#543）で通らないように、正しい印を付ける
            }, withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        var noMarkToken = await r.S.Clerk.SendAsync(HttpMethod.Post, $"{Billing}/{r.VisitSubmissionId}/awaiting-billing-marks",
            new JsonObject { ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId }, withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, noMarkToken.StatusCode);
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
    }

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [InlineData("{}")]
    [InlineData("{\"patientId\":\"not-a-guid\",\"idempotencyKey\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{\"patientId\":null,\"idempotencyKey\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{\"idempotencyKey\":\"not-a-guid\",\"patientId\":\"PATIENT\"}")]
    public async Task MD14_a_send_with_a_missing_or_malformed_body_is_400_and_nothing_is_written(string body)
    {
        var r = await ReadyAsync();
        var json = JsonNode.Parse(body.Replace("PATIENT", r.PatientId, StringComparison.Ordinal))!.AsObject();
        // 患者・鍵の誤りで 400 になることを見るので、空の本文（{}）のほかは正しい印を付ける（「印がない」の 400（#543）で通らないように）
        if (json.Count > 0) json["expectedContentsVersion"] = await CurrentContentsVersionAsync(r.S.Clerk, r.EncounterId);
        var response = await r.S.Clerk.PostAsync(MdPath(r.EncounterId), json);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"] + _calls["FindMedicalDataAsync"]);
    }

    [Fact]
    [Trait("Req", "REQ-501-6")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD15_logs_and_audit_carry_neither_drug_contents_nor_the_other_side_references_or_patient_numbers()
    {
        // 送信・エラー80 の照会・送る前の確かめの 409 のすべての経路を通す
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var r = await ReadyAsync(ReceiptSystemOwner, setup: s, prescriptions: m => [[OnceLine(m, 1), TimedLine(m, 2)]],
            number: FaultNumber(s.Tenant.Id, "MedicalDataStoredThenTimeout", today));
        var state = await SendMdOkAsync(r);
        Assert.Equal("accepted", Status(await InquireOkAsync(s.Clerk, new Visit(s, r.PatientId, r.ZeroNumber, r.EncounterId, r.Number, "", 0), SubmissionIdOf(state))));
        var dataRef = (await MdLedgerAsync(SubmissionIdOf(state)))[1].DataRef!;

        var blocked = await ReadyAsync(ReceiptSystemOwner, setup: s, masters: r.M, person: 2);
        var placed = Md().Place(s.Tenant.Id, blocked.Number, today, "01", "D0001", DateTimeOffset.UtcNow.AddHours(-1));
        await AssertStatusAsync(await SendMdAsync(blocked), HttpStatusCode.Conflict, "receipt-medical-data-exists");
        _ = await PreviewAsync(s.Clerk, r.EncounterId);

        var words = new[] { dataRef, placed, r.Number, blocked.Number, ClaimA, ClaimInsulin, DrugAName, "架空インスリン注" };
        AssertNoWordInLogs(words);
        foreach (var (_, _, text) in LevelLog.Lines)
            foreach (var word in words) IdentifierNoise.AssertDoesNotContainOutsideIds(word, text, "ログ");
        foreach (var word in words) Assert.False(await AuditRowsContainAsync(s.Tenant, word), $"監査に {word} が出ている");
        // 送信の監査は受付・患者・明細の件数（6.1 の手順10）
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.medical_data_submitted", r.PatientId));
    }
}