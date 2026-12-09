using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 訂正・取消と、受付の状態・会計連携のつながり（#422、リスクA。H1。HZ-105・HZ-106・HZ-108・HZ-111）の受入試験。実装より先に qa が書いた。
/// 設計メモ docs/specs/record-corrections.md の 3.1（記録がすべて取消された受付は状態をそのままにし、印を出し、取り消せるようにする。ADR-0037 の決定3）・4.2・6.6・7.5・12.1 の H1。
/// IEncounterRecordFacts の新しい項目（LastCorrectedAt・LastVoidedAt・LastChangedAt）はまだないので、名前で読む（反射）。型が変わってもこの試験のビルドは通り、実装の前は落ちる。
/// 推測した点は <see cref="Issue422TestBase"/> の冒頭。
/// </summary>
public sealed class Issue422EncounterAndBillingTests : Issue422TestBase
{
    // ---------- 受付の状態（3.1・6.6） ----------

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ108_H1_when_every_record_of_a_finished_encounter_is_voided_the_status_stays_the_list_marks_it_and_the_encounter_can_be_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e, r, v) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1の診察");
        Assert.False(RowOf(await ListAsync(s.Clerk), e)!["recordsAllVoided"]!.GetValue<bool>());

        await VoidOkAsync(s.Physician, r, p1b.Id, e, v);

        // 状態は後ろへ戻らない（visit-flow.md 6.1）
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, e));
        Assert.True(RowOf(await ListAsync(s.Clerk), e)!["recordsAllVoided"]!.GetValue<bool>()); // 受付一覧の印（7.5）

        // 診察終了からでも、生きている記録がなければ取り消せる（新しく許す。6.6）
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e, p1b.Id, "架空の理由：来院していない患者の受付")).StatusCode);
        Assert.Equal("cancelled", await StatusOfAsync(s.Clerk, e));
        Assert.Equal(1L, await CountVoidingsAsync(s.Tenant)); // 取消した記録は残る
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ105_H1_an_encounter_that_still_has_a_live_record_cannot_be_cancelled_and_is_not_marked()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var (e, r1, v1) = await FinalizedRecordOnNewEncounterAsync(s, p.Id, "一つ目");
        await FinalizedRecordAsync(s.Physician, e, p.Id, "二つ目");
        await VoidOkAsync(s.Physician, r1, p.Id, e, v1);

        await AssertProblemAsync(await CancelAsync(s.Clerk, e, p.Id, "架空の理由"), HttpStatusCode.Conflict, "encounter-has-records");
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, e));
        Assert.False(RowOf(await ListAsync(s.Clerk), e)!["recordsAllVoided"]!.GetValue<bool>());
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ105_H1_a_live_correction_draft_blocks_the_cancel_of_the_encounter()
    {
        // 訂正の途中の下書き（生きている記録）がある受付は取り消せない
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var (e, r, v) = await FinalizedRecordOnNewEncounterAsync(s, p.Id);
        await StartCorrectionOkAsync(s.Physician, r, p.Id, e, v);

        await AssertProblemAsync(await CancelAsync(s.Clerk, e, p.Id, "架空の理由"), HttpStatusCode.Conflict, "encounter-has-records");
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ105_H1_an_in_examination_encounter_whose_only_draft_was_discarded_can_be_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, e, p.Id)).StatusCode);
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        await DiscardOkAsync(s.Physician, recordId, p.Id, e, 1, 1, revision);

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e, p.Id, "架空の理由")).StatusCode);
        Assert.False(RowOf(await ListAsync(s.Clerk), e)?["recordsAllVoided"]?.GetValue<bool>() ?? false); // 取消の印は「取消した記録がある」ときだけ
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_H1_voiding_and_cancelling_the_same_encounter_at_the_same_time_never_leaves_a_cancelled_encounter_with_a_live_record()
    {
        // 取消（記録）と受付の取消は同じ受付の行をロックする（6.6）。2つの記録の片方の取消と、受付の取消を同時に送る
        for (var i = 0; i < 5; i++)
        {
            var s = await SetUpReceptionAsync($"kakuu-{i + 10:D2}", "架空第一クリニック");
            var p = await RegisterOkAsync(s.Clerk, Person(1));
            var (e, r1, v1) = await FinalizedRecordOnNewEncounterAsync(s, p.Id, "一つ目");
            await FinalizedRecordAsync(s.Physician, e, p.Id, "二つ目");

            var results = await Task.WhenAll(
                VoidAsync(s.Physician, r1, p.Id, e, v1, "架空の理由"),
                CancelAsync(s.Clerk, e, p.Id, "架空の理由"));

            Assert.Equal(HttpStatusCode.OK, results[0].StatusCode); // 取消（記録）はどちらの順でも通る
            Assert.Equal(HttpStatusCode.Conflict, results[1].StatusCode);
            Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, e)); // 生きている記録（二つ目）があるので取り消せない
        }
    }

    // ---------- 会計連携（4.2、12.1 の H1） ----------

    /// <summary>来院の送信は医師・診療科の対応表が要る（#427）ので、準備で入れる。</summary>
    protected override Task OnReceptionSetUpAsync(Setup setup) => LinkReceiptCodesForBillingAsync(setup);

    private static async Task LinkReceiptAsync(Setup s, string patientId, string patientNumber, string external)
    {
        var response = await s.Clerk.PostAsync($"/api/patients/{patientId}/receipt-system-link", new JsonObject
        {
            ["externalPatientNumber"] = external,
            ["confirmedPatientNumber"] = patientNumber,
        });
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    private static Task<HttpResponseMessage> SubmitAsync(Browser browser, string encounterId, string patientId) =>
        browser.PostAsync($"{Enc}/{encounterId}/billing-submissions", new JsonObject
        {
            ["idempotencyKey"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
        });

    [Fact]
    [Trait("Req", "REQ-505")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ106_H1_a_finished_encounter_whose_records_are_all_voided_cannot_be_sent_to_billing()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(2));
        await LinkReceiptAsync(s, p.Id, p.Number, "ZQ4221X");
        var (e, r, v) = await FinalizedRecordOnNewEncounterAsync(s, p.Id);
        await VoidOkAsync(s.Physician, r, p.Id, e, v);

        var response = await SubmitAsync(s.Clerk, e, p.Id);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "no-finalized-record"); // 取消を数えない（4.2）
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM billing_link.submission WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-505")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-111")]
    // #431（billing-link-m3.md 12.8・12.11）で期待を置き換えた。当初は「送った受付は取り消せない」（409 encounter-billing-submitted。#422 の仮の止め）を確かめていたが、
    // 止めは状態でなく会計連携の台帳の答え（IEncounterReceiptCancellationCheck）に替わった。この試験の来院の送信は、模擬の相手が医師コードを知らないので拒まれ（rejected）、
    // レセコンに何もないので、記録をすべて取消した受付は取り消せる（それまでは「記録はすべて取消」の印が出る）。
    // レセコンの受付が生きている受付が 409 receipt-visit-cancellation-required で止まり、レセコンの受付を取り消した後に取消になることは
    // Issue431VisitCancellationTests.M3B21_HZ123_reception_cancel_of_an_encounter_whose_visit_was_accepted_on_a_zero_clinic_is_409_receipt_visit_cancellation_required_and_writes_nothing と M3B21_the_receipt_visit_cancellation_cancels_the_mock_visit_then_the_encounter_in_the_same_transaction_and_the_appointment_goes_back_to_booked が確かめる。
    public async Task HZ111_H1_after_a_rejected_send_a_voided_encounter_stays_marked_and_can_be_cancelled_because_nothing_is_at_the_receipt_system()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(2));
        await LinkReceiptAsync(s, p.Id, p.Number, "ZQ4222X");
        var (e, r, v) = await FinalizedRecordOnNewEncounterAsync(s, p.Id);
        Assert.Equal(HttpStatusCode.OK, (await SubmitAsync(s.Clerk, e, p.Id)).StatusCode);
        Assert.Equal("awaiting_billing", await StatusOfAsync(s.Clerk, e));
        await VoidOkAsync(s.Physician, r, p.Id, e, v);
        Assert.True(RowOf(await ListAsync(s.Clerk), e)!["recordsAllVoided"]!.GetValue<bool>());

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e, p.Id, "架空の理由")).StatusCode);
        Assert.Equal("cancelled", await StatusOfAsync(s.Clerk, e));
    }

    /// <summary>IEncounterRecordFacts を、作業の単位の中で呼んで、項目を名前で読む。</summary>
    private async Task<Dictionary<string, object?>> FactsAsync(TestTenant tenant, string encounterId)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().BeginAsync(Ct);
        var facts = await scope.ServiceProvider.GetRequiredService<IEncounterRecordFacts>().GetAsync(new EncounterId(Guid.Parse(encounterId)), Ct);
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var name in new[] { "FinalizedPhysicianRecordCount", "LastFinalizedAt", "LastCorrectedAt", "LastVoidedAt", "LastChangedAt" })
        {
            var property = facts.GetType().GetProperty(name)
                ?? throw new Xunit.Sdk.XunitException($"EncounterRecordFacts に {name} がない（record-corrections.md 4.2）");
            result[name] = property.GetValue(facts);
        }

        return result;
    }

    private async Task<DateTimeOffset> RequestedAtAsync(TestTenant tenant, string encounterId) =>
        (DateTimeOffset)(DateTime)(await ScalarAdminAsync(
            "SELECT max(requested_at) FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = @e", ("t", tenant.Id), ("e", Guid.Parse(encounterId))))!;

    [Fact]
    [Trait("Req", "REQ-505")]
    [Trait("Hazard", "HZ-111")]
    public async Task HZ111_H1_facts_report_the_last_finalize_correction_and_voiding_times_and_a_change_after_sending_is_later_than_the_request()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        await LinkReceiptAsync(s, p.Id, p.Number, "ZQ4223X");
        var (e, r, v1) = await FinalizedRecordOnNewEncounterAsync(s, p.Id);

        var initial = await FactsAsync(s.Tenant, e);
        Assert.Equal(1, initial["FinalizedPhysicianRecordCount"]);
        Assert.NotNull(initial["LastFinalizedAt"]);
        Assert.Null(initial["LastCorrectedAt"]);
        Assert.Null(initial["LastVoidedAt"]);
        Assert.Equal(initial["LastFinalizedAt"], initial["LastChangedAt"]);

        // 送る。送った時点では「変わった」にならない
        Assert.Equal(HttpStatusCode.OK, (await SubmitAsync(s.Clerk, e, p.Id)).StatusCode);
        var requestedAt = await RequestedAtAsync(s.Tenant, e);
        Assert.False((DateTimeOffset)initial["LastChangedAt"]! > requestedAt);

        // 送った後に訂正：LastCorrectedAt が入り、LastChangedAt が送信より後（BL-5 が「送った後に変わった」と判定できる）
        var v2 = await CorrectOkAsync(s.Physician, r, p.Id, e, v1);
        var corrected = await FactsAsync(s.Tenant, e);
        Assert.Equal(1, corrected["FinalizedPhysicianRecordCount"]);
        Assert.Equal(initial["LastFinalizedAt"], corrected["LastFinalizedAt"]); // 版1の確定の時刻のまま（4.2）
        Assert.NotNull(corrected["LastCorrectedAt"]);
        Assert.True((DateTimeOffset)corrected["LastChangedAt"]! > requestedAt);
        Assert.Equal(corrected["LastCorrectedAt"], corrected["LastChangedAt"]);
        var correctedAtInDb = (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT finalized_at FROM records.record_version WHERE id = @i", ("i", Guid.Parse(v2))))!;
        Assert.Equal(correctedAtInDb, (DateTimeOffset)corrected["LastCorrectedAt"]!); // DB の now() で入れた値（REQ-320 の2）

        // 取消：数から外れ、LastVoidedAt が最後
        await VoidOkAsync(s.Physician, r, p.Id, e, v2);
        var voided = await FactsAsync(s.Tenant, e);
        Assert.Equal(0, voided["FinalizedPhysicianRecordCount"]);
        Assert.NotNull(voided["LastVoidedAt"]);
        Assert.Equal(voided["LastVoidedAt"], voided["LastChangedAt"]);
        Assert.True((DateTimeOffset)voided["LastVoidedAt"]! >= (DateTimeOffset)corrected["LastCorrectedAt"]!);
        var voidedAtInDb = (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT voided_at FROM records.record_voiding WHERE record_id = @r", ("r", Guid.Parse(r))))!;
        Assert.Equal(voidedAtInDb, (DateTimeOffset)voided["LastVoidedAt"]!);
    }

    [Fact]
    [Trait("Req", "REQ-505")]
    [Trait("Hazard", "HZ-111")]
    public async Task HZ111_H1_saving_or_discarding_a_correction_draft_does_not_change_the_facts()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var (e, r, v1) = await FinalizedRecordOnNewEncounterAsync(s, p.Id);
        var before = await FactsAsync(s.Tenant, e);

        var (n, revision) = await StartCorrectionOkAsync(s.Physician, r, p.Id, e, v1);
        revision = await SaveCorrectionOkAsync(s.Physician, r, p.Id, e, revision, "架空の理由");
        await DiscardOkAsync(s.Physician, r, p.Id, e, n, 1, revision);

        var after = await FactsAsync(s.Tenant, e);
        foreach (var key in before.Keys) Assert.Equal(before[key], after[key]); // 下書きの保存・破棄は数えない（4.2）
    }

    // ---------- 受付一覧の印の口（4.2 の IEncounterRecordStateSource） ----------

    [Fact]
    [Trait("Req", "REQ-103-5")]
    public async Task H1_the_encounter_record_state_source_is_defined_by_reception_and_registered()
    {
        var port = typeof(IEncounterRecordPresence).Assembly.GetType("Zero.Modules.Reception.IEncounterRecordStateSource")
            ?? throw new Xunit.Sdk.XunitException("Reception に IEncounterRecordStateSource がない（record-corrections.md 4.2）");
        Assert.True(port.IsInterface && port.IsPublic);
        Assert.NotNull(typeof(IEncounterRecordPresence).Assembly.GetType("Zero.Modules.Reception.EncounterRecordState"));
        await using var scope = Services.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetService(port)); // 登録がなければ起動を止める（4.2）。起動した以上は登録がある
    }
}
