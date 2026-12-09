using System.Net;

using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：医師の確定と同時の送信（受入条件3・5、REQ-501 の2・7。設計メモ billing-automation.md 8節・9節。HZ-107・HZ-106・HZ-111）。
/// 並び：BL8-06 送る順 → BL8-07 既定と設定の前の受付 → BL8-08 確定は BillingLink に頼らない → BL8-10 止まった・期限切れ → BL8-18 設定を戻す
/// → BL8-19 照らし合わせの患者 → BL8-20 持ち主の設定を変えた後 → 「不明」を送り直さない。
/// </summary>
public sealed class Issue434AutoSendOnFinalizeTests : Issue434Base
{
    // ======================= BL8-06：zero は来院 → 受理 → 中途データ、receipt_system は結び付けを待つ =======================

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_06_in_a_zero_owner_clinic_the_rounds_after_finalizing_send_the_visit_then_the_medical_data_as_automatic()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);

        await RoundAsync(s);

        var job = await JobAsync(r.EncounterId);
        Assert.NotNull(job);
        Assert.Equal(Guid.Parse(r.PatientId), (Guid)job!["patient_id"]!);
        Assert.Equal(ZeroOwner, (string?)job["owner"]);
        var visit = Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "visit_registration");
        Assert.Equal(("auto_on_finalize", (Guid?)null), (visit.RequestedByKind, visit.RequestedBy));
        Assert.Equal((Guid)job["visit_idempotency_key"]!, visit.Key);
        var first = Assert.Single(await AttemptsOfAsync(visit.Id.ToString()));
        Assert.Equal(("auto_on_finalize", (Guid?)null, "accepted"), (first.Kind, first.StartedBy, first.Outcome));

        for (var i = 0; i < 3 && await JobOutcomeAsync(r.EncounterId) is null; i++) await RoundAsync(s); // 受理で結び付けができた後の一回りで中途データへ

        var md = Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "medical_data");
        Assert.Equal(("auto_on_finalize", (Guid?)null), (md.RequestedByKind, md.RequestedBy));
        Assert.Equal((Guid)job["medical_data_idempotency_key"]!, md.Key);
        Assert.Equal("accepted", (await MdLedgerAsync(md.Id.ToString()))[^1].Outcome);
        Assert.Equal(("submitted", (string?)null, (string?)null), await JobOutcomeAsync(r.EncounterId));
        Assert.Equal("submitted", StateName(await AutoSendAsync(s.Clerk, r.EncounterId)));
        Assert.Equal("awaiting_billing", await EncounterStatusAsync(r.EncounterId)); // 受付一覧で「会計待ち」（12.2 の2）
        var audit = Assert.Single(await AuditOfAsync(s.Tenant, "billing_link.auto_send_requested"));
        Assert.Equal(("system", (Guid?)Guid.Parse(r.PatientId)), (audit.ActorKind, audit.Patient));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_06_in_a_receipt_system_owner_clinic_the_job_waits_for_the_link_and_then_sends_only_the_medical_data()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);

        await RoundAsync(s);
        await RoundAsync(s);

        Assert.NotNull(await JobAsync(r.EncounterId));
        Assert.Empty(await SubmissionsOfAsync(r.EncounterId)); // 結び付けがないので待つ（8.3 の3 の d）。来院は送らない
        Assert.Null(await JobOutcomeAsync(r.EncounterId));
        Assert.Equal("pending", StateName(await AutoSendAsync(s.Clerk, r.EncounterId)));

        await LinkLaterAsync(r, 1);
        await RoundAsync(s);

        var only = Assert.Single(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal(("medical_data", "auto_on_finalize"), (only.Kind, only.RequestedByKind));
        Assert.Equal("accepted", (await MdLedgerAsync(only.Id.ToString()))[^1].Outcome);
        Assert.Equal("submitted", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_06_a_busy_automatic_medical_data_send_ends_the_job_as_submitted_and_the_busy_resend_takes_over()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await LinkLaterAsync(r, 1);
        Respond("SubmitMedicalDataAsync", "OtherTerminalInUse", "90");

        await RoundAsync(s);

        Assert.Equal("submitted", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
        var md = Assert.Single(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal("waiting", StateName(await MdAutoResendAsync(s.Clerk, r.EncounterId)));

        await RoundAsync(s, await DueAsync(md.Id.ToString()));

        Assert.Equal(["auto_on_finalize", "auto_terminal_busy_resend"], (await AttemptsOfAsync(md.Id.ToString())).Select(a => a.Kind).ToArray());
        Assert.Single(await SubmissionsOfAsync(r.EncounterId));
    }

    // ======================= BL8-07：既定では送らない・設定の前に診察終了になった受付は対象にしない =======================

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_07_by_default_finalizing_sends_nothing_and_creates_no_job()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var r = await FinalizedAsync(s, 1);
        await LinkLaterAsync(r, 1);
        var before = await Written431Async(s.Tenant);

        await RoundAsync(s);
        await RoundAsync(s);

        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Equal(0, await JobsAsync(s.Tenant));
        Assert.Null(await AutoSendAsync(s.Clerk, r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_07_an_encounter_finalized_before_switching_to_on_finalize_is_not_sent_but_one_finalized_after_is()
    {
        var s = await SetUpReceptionAsync();
        var before = await FinalizedAsync(s, 1);
        await UseOnFinalizeAsync(s);
        var after = await FinalizedAsync(s, 2);

        await RoundAsync(s);

        Assert.Null(await JobAsync(before.EncounterId));
        Assert.Empty(await SubmissionsOfAsync(before.EncounterId));
        Assert.Null(await AutoSendAsync(s.Clerk, before.EncounterId));
        Assert.NotNull(await JobAsync(after.EncounterId));
        Assert.NotEmpty(await SubmissionsOfAsync(after.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_07_an_encounter_not_yet_finalized_gets_no_job()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var p = await PatientAsync(s, 1, NewNumber());
        var open = await EncounterAsync(s, p.PatientId); // 受付のまま（診察終了でない）

        await RoundAsync(s);

        Assert.Null(await JobAsync(open));
        Assert.Equal(0, await SubmissionsAsync(s.Tenant));
    }

    // ======================= BL8-08：記録の確定は BillingLink に頼らない（REQ-501 の7、ADR-0023 決定6） =======================

    [Fact]
    [Trait("Req", "REQ-501-7")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_08_finalizing_succeeds_and_calls_nothing_outside_while_the_billing_tables_cannot_be_written_and_the_part_does_not_answer()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var visitHeld = Hold("SubmitVisitAsync");
        var mdHeld = Hold("SubmitMedicalDataAsync");
        await BlockBillingTablesAsync(true);
        try
        {
            var r = await FinalizedAsync(s, 1); // 中で記録の確定が 200 であることを確かめる

            Assert.Equal(0, CallsOf("SubmitVisitAsync") + CallsOf("SubmitMedicalDataAsync") + CallsOf("ListVisitsAsync"));
            Assert.Equal(0, await JobsAsync(s.Tenant)); // 仕事の行は確定のトランザクションでは作らない（8.1 の案 B）
            Assert.Equal("examination_finished", await EncounterStatusAsync(r.EncounterId));
        }
        finally
        {
            await BlockBillingTablesAsync(false);
            visitHeld.Release();
            mdHeld.Release();
            Unscript();
        }
    }

    /// <summary>BillingLink の仕事と台帳の表への INSERT を、所有者の接続のトリガーで失敗させる・戻す。</summary>
    private async Task BlockBillingTablesAsync(bool on)
    {
        foreach (var table in new[] { "auto_send_request", "submission", "submission_attempt" })
        {
            var sql = on
                ? $"""
                   CREATE OR REPLACE FUNCTION public.qa434_block() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'qa434: insert blocked'; END $$;
                   CREATE TRIGGER qa434_block BEFORE INSERT ON billing_link.{table} FOR EACH ROW EXECUTE FUNCTION public.qa434_block();
                   """
                : $"DROP TRIGGER IF EXISTS qa434_block ON billing_link.{table}";
            await ExecAdminAsync(sql);
        }
    }

    // ======================= BL8-10：409 で止まる・日をまたいで期限切れ =======================

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-106")]
    public async Task BL8_10_a_medical_data_409_blocks_the_job_with_its_code_and_kind_and_it_is_not_tried_again()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1, m => [[NotConvertibleLine(m)]]);
        await LinkLaterAsync(r, 1);

        await RoundAsync(s);

        Assert.Equal(("blocked", "dose-not-convertible", "medical_data"), await JobOutcomeAsync(r.EncounterId));
        Assert.Empty(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        var shown = await AutoSendAsync(s.Clerk, r.EncounterId);
        Assert.Equal(("blocked", "dose-not-convertible", "medical_data"), (StateName(shown), (string?)shown!["blockedCode"], (string?)shown["blockedKind"]));

        await RoundAsync(s);
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-106")]
    public async Task BL8_10_a_visit_409_blocks_the_job_as_visit_registration()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var v = await FinalizedVisitAsync(s, 1, NewNumber(), link: false); // 患者番号の対応がない（409 patient-link-missing）

        await RoundAsync(s);

        Assert.Equal(("blocked", "patient-link-missing", "visit_registration"), await JobOutcomeAsync(v.EncounterId));
        Assert.Equal(0, CallsOf("SubmitVisitAsync"));
        Assert.Equal("blocked", StateName(await AutoSendAsync(s.Clerk, v.EncounterId)));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_10_a_job_still_waiting_on_the_next_day_expires_and_is_not_sent_later()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await RoundAsync(s);
        Assert.Null(await JobOutcomeAsync(r.EncounterId));

        await RoundAsync(s, TokyoAt(r.R.Today.AddDays(1), 9 * 60)); // 翌日の朝

        Assert.Equal("expired", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
        Assert.Equal("expired", StateName(await AutoSendAsync(s.Clerk, r.EncounterId)));

        await LinkLaterAsync(r, 1);
        await RoundAsync(s);
        Assert.Empty(await SubmissionsOfAsync(r.EncounterId)); // 期限切れの仕事は進めない（医事職員が手で送る）
    }

    // ======================= BL8-18：設定を職員の操作に戻す =======================

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_18_switching_back_to_staff_operation_withdraws_waiting_jobs_in_that_round_and_switching_again_does_not_revive_them()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var a = await FinalizedAsync(s, 1);
        var b = await FinalizedAsync(s, 2);
        await RoundAsync(s);
        Assert.Equal(2, await JobsAsync(s.Tenant));

        await SetSettingAsync(s, SendTriggerKey, StaffOperation);
        await RoundAsync(s);

        Assert.Equal("withdrawn", (await JobOutcomeAsync(a.EncounterId))?.Outcome);
        Assert.Equal("withdrawn", (await JobOutcomeAsync(b.EncounterId))?.Outcome);
        Assert.Equal("withdrawn", StateName(await AutoSendAsync(s.Clerk, a.EncounterId)));

        await UseOnFinalizeAsync(s);
        await LinkLaterAsync(a, 1);
        await RoundAsync(s);

        Assert.Empty(await SubmissionsOfAsync(a.EncounterId));
        Assert.Equal("withdrawn", (await JobOutcomeAsync(a.EncounterId))?.Outcome);
        Assert.Equal(2, await JobsAsync(s.Tenant)); // 受付ごとに仕事は1つ。作り直さない
        var staff = await SendMdAsync(s.Clerk, a.EncounterId, a.PatientId); // 医事職員は手で送れる
        Assert.Equal(HttpStatusCode.OK, staff.StatusCode);
    }

    // ======================= BL8-19：確定と同時の送信の照らし合わせは仕事の行の患者 =======================

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-106")]
    public async Task BL8_19_the_automatic_send_checks_the_patient_kept_on_the_job_not_a_fresh_read_of_the_encounter()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await LinkLaterAsync(r, 1);
        var other = await PatientAsync(s, 2, NewNumber());
        // 仕事を見つけた後に受付と患者の組が変わった形：仕事の行の患者が受付の患者と違う（管理用の接続で、見つける前に仕事を置く）
        await ExecAdminAsync("""
            INSERT INTO billing_link.auto_send_request (tenant_id, id, encounter_id, patient_id, service_date, owner, visit_idempotency_key, medical_data_idempotency_key, detected_at)
            VALUES (@t, gen_random_uuid(), @e, @p, @d, 'receipt_system', gen_random_uuid(), gen_random_uuid(), now())
            """, ("t", s.Tenant.Id), ("e", Guid.Parse(r.EncounterId)), ("p", Guid.Parse(other.PatientId)), ("d", r.R.Today));

        await RoundAsync(s);

        Assert.Empty(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        var outcome = await JobOutcomeAsync(r.EncounterId);
        Assert.Equal("blocked", outcome?.Outcome);
        Assert.Equal("medical_data", outcome?.Kind);
    }

    // ======================= BL8-20：持ち主の設定を変えた後 =======================

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_20_after_switching_the_owner_to_zero_an_unlinked_job_sends_the_visit_and_a_linked_job_sends_only_the_medical_data()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var unlinked = await FinalizedAsync(s, 1);
        var linked = await FinalizedAsync(s, 2);
        await RoundAsync(s);
        Assert.Equal(ReceiptSystemOwner, (string?)(await JobAsync(unlinked.EncounterId))!["owner"]);
        await LinkLaterAsync(linked, 2);

        await SetOwnerAsync(s, ZeroOwner);
        await RoundAsync(s);

        var visit = Assert.Single(await SubmissionsOfAsync(unlinked.EncounterId));
        Assert.Equal(("visit_registration", "auto_on_finalize"), (visit.Kind, visit.RequestedByKind));
        Assert.Equal((Guid)(await JobAsync(unlinked.EncounterId))!["visit_idempotency_key"]!, visit.Key);
        var md = Assert.Single(await SubmissionsOfAsync(linked.EncounterId)); // 結び付けがあれば持ち主を問わず来院を送らない
        Assert.Equal("medical_data", md.Kind);
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_20_after_switching_the_owner_to_receipt_system_an_unlinked_zero_job_waits_and_sends_no_visit()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        FailVisitList(s.Tenant.Id, await DbTodayAsync()); // 最初の一回りは来院の送る前の確かめで 503（仕事は終えずに残る）
        var r = await FinalizedAsync(s, 1);
        await RoundAsync(s);
        Assert.NotNull(await JobAsync(r.EncounterId));
        Assert.Empty(await SubmissionsOfAsync(r.EncounterId));
        FailVisitList(s.Tenant.Id, r.R.Today, restore: true);

        await SetOwnerAsync(s, ReceiptSystemOwner);
        await RoundAsync(s);

        Assert.Empty(await SubmissionsOfAsync(r.EncounterId)); // 今の設定が正（ADR-0035 決定2）。来院を送らない
        Assert.Null(await JobOutcomeAsync(r.EncounterId));
    }

    // ======================= 受入条件5：確定と同時の送信でも「不明」は送り直さない =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_an_unknown_automatic_visit_send_is_not_resent_and_the_job_waits_then_expires()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        Respond("SubmitVisitAsync", "Unknown", "Timeout", null);

        await RoundAsync(s);
        var visit = Assert.Single(await SubmissionsOfAsync(r.EncounterId));
        await MakeAttemptsOldAsync(s.Tenant, visit.Id.ToString());
        await RoundAsync(s);
        await RoundAsync(s, TokyoAt(r.R.Today, 23 * 60 + 59)); // 同じ日の終わり。現在時刻+1時間だと東京の0時をまたいで期限切れになり、ときどき落ちた（#503）

        Assert.Single(await AttemptsOfAsync(visit.Id.ToString()));
        Assert.Equal(1, CallsOf("SubmitVisitAsync"));
        Assert.Equal(0, CallsOf("FindVisitAsync"));
        Assert.Null(await JobOutcomeAsync(r.EncounterId)); // 結び付けができないので待つ（8.4）

        await RoundAsync(s, TokyoAt(r.R.Today.AddDays(1), 9 * 60));
        Assert.Equal("expired", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
        Assert.Equal(1, CallsOf("SubmitVisitAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_an_unknown_automatic_medical_data_send_ends_the_job_as_submitted_and_is_not_resent()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await LinkLaterAsync(r, 1);
        Respond("SubmitMedicalDataAsync", "Unknown", "Timeout", null);

        await RoundAsync(s);
        var md = Assert.Single(await SubmissionsOfAsync(r.EncounterId));
        await MakeAttemptsOldAsync(s.Tenant, md.Id.ToString());
        await RoundAsync(s, TokyoAt(r.R.Today, 23 * 60 + 59)); // 同じ日の終わり。現在時刻+1時間だと東京の0時をまたいで期限切れになり、ときどき落ちた（#503）

        Assert.Equal("submitted", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
        Assert.Single(await AttemptsOfAsync(md.Id.ToString()));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
    }
}
