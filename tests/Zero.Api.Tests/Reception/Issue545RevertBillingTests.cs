using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 「診察終了」からの戻しを、会計連携の台帳の事実で止める（#545、リスクA。HZ-157）。実装より先に、実装者とは別に qa が書いた。
/// 設計メモ docs/specs/reception-list-remaining.md の 4.3（不変条件・確定と同時の送信の仕事）、5.2（IEncounterRevertBlockers の規則）、9節、12.1 の RL-10・RL-12・RL-17。
/// 台帳の行は会計連携の本物の API と背景の処理（模擬の相手）で作る。仕事を作った直後の形（送信の行がまだない）だけは、背景の処理の一回りの中で止められないので、
/// #434 の BL8-19 と同じく管理用の接続で仕事の行を入れて作る。
/// </summary>
public sealed class Issue545RevertBillingTests : Issue545Base
{
    /// <summary>止める場面の受付を作り、受付と患者を返す。受付は「診察終了」のまま（前提として確かめる）。</summary>
    private async Task<(Setup S, string E, string P)> BlockedCaseAsync(string kind)
    {
        var s = await SetUpReceptionAsync();
        string e, p;
        switch (kind)
        {
            // 中途データの送信は、受付を「会計待ち」に進める（billing-medical-data.md 6節の送信の手順10。receipt_system の受付はここで初めて進む）。
            // そのため「診察終了」のまま中途データの行がある受付は API では作れず、この場面には置かない。中途データを送った受付は
            // RL10_a_receipt_system_encounter_after_sending_medical_data_is_awaiting_billing_and_cannot_be_reverted で確かめる。
            case "settlement_inquiry": // 会計の結果の照会だけをした
            {
                await SetOwnerAsync(s, ReceiptSystemOwner);
                var r = await Ready431Async(setup: s, owner: ReceiptSystemOwner, person: 1);
                var body = Distinct(1);
                RegisterPatientAtReceipt(s.Tenant.Id, r.R.Number, (string)body["nameKana"]!,
                    DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                await InquireOkAsync542(s.Clerk, r.EncounterId, r.PatientId);
                (e, p) = (r.EncounterId, r.PatientId);
                break;
            }

            case "job_waiting_for_link": // 持ち主 receipt_system・確定と同時の送信：結び付けを待つ仕事（送信の行はまだない）
            {
                await SetOwnerAsync(s, ReceiptSystemOwner);
                await UseOnFinalizeAsync(s);
                var r = await FinalizedAsync(s, 1);
                await RoundAsync(s);
                Assert.NotNull(await JobAsync(r.EncounterId));
                Assert.Empty(await SubmissionsOfAsync(r.EncounterId));
                Assert.Null(await JobOutcomeAsync(r.EncounterId));
                (e, p) = (r.EncounterId, r.PatientId);
                break;
            }

            case "job_just_created": // 仕事を作った直後（送信の前）。背景の処理の一回りの中では止められないので、仕事の行だけを入れる（BL8-19 と同じ形）
            {
                await UseOnFinalizeAsync(s);
                var r = await FinalizedAsync(s, 1);
                await ExecAdminAsync("""
                    INSERT INTO billing_link.auto_send_request (tenant_id, id, encounter_id, patient_id, service_date, owner, visit_idempotency_key, medical_data_idempotency_key, detected_at)
                    VALUES (@t, gen_random_uuid(), @e, @p, @d, 'zero', gen_random_uuid(), gen_random_uuid(), now())
                    """, ("t", s.Tenant.Id), ("e", Guid.Parse(r.EncounterId)), ("p", Guid.Parse(r.PatientId)), ("d", await DbTodayAsync()));
                (e, p) = (r.EncounterId, r.PatientId);
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }

        Assert.Equal("examination_finished", await StatusAsync(e)); // 前提：会計連携の行があっても「診察終了」のまま
        return (s, e, p);
    }

    // ======================= RL-10：止める場面 =======================

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-157")]
    [InlineData("settlement_inquiry")]
    [InlineData("job_waiting_for_link")]
    [InlineData("job_just_created")]
    public async Task RL10_a_finished_encounter_with_billing_activity_or_an_unfinished_auto_send_job_cannot_be_reverted_and_the_list_says_why(string kind)
    {
        var (s, e, p) = await BlockedCaseAsync(kind);
        var row = await RowOkAsync(s.Clerk, e);
        Assert.Equal("in_examination", RevertToOf(row)); // 戻せる組だが、会計連携が止める（7.1）
        Assert.Equal("billingActivity", BlockedByOf(row));
        Assert.Equal("billingActivity", BlockedByOf(await GetEncounterAsync(s.Physician, e)));
        var written = await WrittenByRevertAsync(s.Tenant, e);
        var submissions = await SubmissionsOfAsync(e);
        var job = await JobAsync(e);

        var response = await RevertNowAsync(s.Physician, e, p, "in_examination");

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "revert-blocked-by-billing");
        Assert.Equal("billingActivity", (string?)(await JsonOf(response))!["blockedBy"]);
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal("examination_finished", await StatusAsync(e));
        Assert.Equal(submissions.Count, (await SubmissionsOfAsync(e)).Count);
        Assert.Equal(job?["id"], (await JobAsync(e))?["id"]);
        Assert.False(await JobOutcomeAsync(e) is { Outcome: "blocked" }, "戻しのせいで仕事が blocked に終わった");
    }

    /// <summary>
    /// RL-10 の中途データの送信の場面。持ち主 receipt_system で結び付けの後に中途データを送ると、受付は「会計待ち」に進む
    /// （billing-medical-data.md 6節の送信の手順10）。「会計待ち」は戻せない状態なので（4.2 の表）、表にない組の 400 と、
    /// 古い画面が「診察終了」と思って送った戻しの 409 で止まり、何も書かれない（RL02 の本物の会計待ちと同じ形）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-157")]
    public async Task RL10_a_receipt_system_encounter_after_sending_medical_data_is_awaiting_billing_and_cannot_be_reverted()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var r = await Ready431Async(setup: s, owner: ReceiptSystemOwner, person: 1);
        Assert.Equal("examination_finished", await StatusAsync(r.EncounterId)); // 結び付けだけでは進まない（linked_only と同じ）
        await SendMdIdAsync(r);
        var (e, p) = (r.EncounterId, r.PatientId);
        Assert.Equal("awaiting_billing", await StatusAsync(e)); // 前提：中途データの送信で「会計待ち」に進んだ
        Assert.Null((await RowOkAsync(s.Clerk, e))["revert"]);
        Assert.Null((await GetEncounterAsync(s.Physician, e))["revert"]);
        var written = await WrittenByRevertAsync(s.Tenant, e);
        var submissions = await SubmissionsOfAsync(e);

        await AssertProblemAsync(await RevertNowAsync(s.Physician, e, p, "examination_finished"), HttpStatusCode.BadRequest, "revert-not-defined");
        // 古い画面が「診察終了」と思って送っても、状態の照らしで止まる
        await AssertProblemAsync(await RevertAsync(s.Physician, e, RevertBody(p, "examination_finished", "in_examination", await SequenceAsync(e))),
            HttpStatusCode.Conflict, "encounter-status-changed");

        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal("awaiting_billing", await StatusAsync(e));
        Assert.Equal(submissions.Count, (await SubmissionsOfAsync(e)).Count);
    }

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-157")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("linked_only")]
    [InlineData("job_blocked")]
    [InlineData("job_withdrawn")]
    [InlineData("same_day_submitted_elsewhere")]
    [InlineData("nothing")]
    public async Task RL10_a_finished_encounter_with_only_a_visit_link_a_finished_job_or_a_same_day_send_elsewhere_can_be_reverted(string kind)
    {
        var s = await SetUpReceptionAsync();
        string e, p;
        switch (kind)
        {
            case "linked_only": // 受付の結び付けだけ（対応づけで、会計の側の進みではない。5.2）
            {
                await SetOwnerAsync(s, ReceiptSystemOwner);
                var r = await Ready431Async(setup: s, owner: ReceiptSystemOwner, person: 1);
                Assert.Equal(1L, await VisitLinksOfAsync(r.EncounterId));
                (e, p) = (r.EncounterId, r.PatientId);
                break;
            }

            case "job_blocked": // 確定と同時の送信が 409（患者番号の対応がない）で blocked に終わった
            {
                await UseOnFinalizeAsync(s);
                var v = await FinalizedVisitAsync(s, 1, NewNumber(), link: false);
                await RoundAsync(s);
                Assert.Equal("blocked", (await JobOutcomeAsync(v.EncounterId))?.Outcome);
                (e, p) = (v.EncounterId, v.PatientId);
                break;
            }

            case "job_withdrawn": // 結び付けを待つ間に、送信のきっかけを職員の操作に戻した（BL8-18）
            {
                await SetOwnerAsync(s, ReceiptSystemOwner);
                await UseOnFinalizeAsync(s);
                var r = await FinalizedAsync(s, 1);
                await RoundAsync(s);
                await SetSettingAsync(s, SendTriggerKey, StaffOperation);
                await RoundAsync(s);
                Assert.Equal("withdrawn", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
                (e, p) = (r.EncounterId, r.PatientId);
                break;
            }

            case "same_day_submitted_elsewhere": // 同じ日・同じ診療科の別の受付が送信済み（この受付には台帳の行がない。HZ-107）
            {
                var first = await FinalizedVisitAsync(s, 1, NewNumber());
                await SubmitOkAsync(s.Clerk, first);
                var second = await FinalizedVisitAsync(s, 1, first.External, existingPatientId: first.PatientId, existingZeroNumber: first.ZeroNumber,
                    sameDayReason: "架空の理由：検査結果の説明のため再度受付");
                Assert.True((bool)(await RowOkAsync(s.Clerk, second.EncounterId))["billing"]!["sameDayVisitSubmittedElsewhere"]!);
                (e, p) = (second.EncounterId, second.PatientId);
                break;
            }

            default:
            {
                var r = await Ready431Async(setup: s, person: 1, link: false);
                (e, p) = (r.EncounterId, r.PatientId);
                break;
            }
        }

        Assert.Equal("examination_finished", await StatusAsync(e));
        var row = await RowOkAsync(s.Clerk, e);
        Assert.Equal("in_examination", RevertToOf(row));
        Assert.Null(BlockedByOf(row));

        var reverted = await RevertOkAsync(s.Physician, e, p, "in_examination");

        Assert.Equal("in_examination", (string?)reverted["status"]);
        Assert.Equal("in_examination", await StatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-157")]
    public async Task RL10_after_a_revert_a_staff_send_is_refused_because_the_encounter_is_not_finished()
    {
        var r = await Ready431Async(link: false);
        await RevertOkAsync(r.S.Physician, r.EncounterId, r.PatientId, "in_examination");

        var send = await SubmitAsync(r.S.Clerk, r.EncounterId, r.PatientId);

        Assert.Equal(HttpStatusCode.Conflict, send.StatusCode); // 「診察終了でない」で止まる（既存の 409。符号は会計連携の設計のまま）
        Assert.Empty(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal("in_examination", await StatusAsync(r.EncounterId));
    }

    // ======================= RL-11：戻した後の処方の守り（HZ-115） =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-115")]
    public async Task RL11_after_reverting_a_prescription_can_be_made_a_draft_blocks_finalizing_the_record_and_finalizing_both_returns_to_finished_without_touching_the_appointment()
    {
        var r = await Ready431Async(link: false, withAppointment: true);
        Assert.Equal("fulfilled", await AppointmentStatusAsync(r.AppointmentId!));
        await RevertOkAsync(r.S.Physician, r.EncounterId, r.PatientId, "in_examination");
        Assert.Equal("fulfilled", await AppointmentStatusAsync(r.AppointmentId!)); // 戻しても「受診済み」は変えない（4.3）

        var (rx, rxRevision) = await DraftRxAsync(r.S, r.EncounterId, r.PatientId, OnceLine(r.R.M)); // 「診察中」なので処方を作れる
        var (recordId, revision) = await CreateDraftOkAsync(r.S.Physician, r.EncounterId, r.PatientId);
        revision = await SaveOkAsync(r.S.Physician, recordId, r.PatientId, r.EncounterId, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");

        var blocked = await FinalizeAsync(r.S.Physician, recordId, r.PatientId, r.EncounterId, revision);
        await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "open-prescription-drafts"); // ADR-0036 の守りは戻しで弱まらない
        Assert.Equal("in_examination", await StatusAsync(r.EncounterId));

        var rxFinal = await r.S.Physician.PostAsync($"/api/prescriptions/{rx}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["expectedRevision"] = rxRevision,
            ["acknowledgedNoteLines"] = new JsonArray(),
        });
        Assert.Equal(HttpStatusCode.OK, rxFinal.StatusCode);
        Assert.Equal("in_examination", await StatusAsync(r.EncounterId)); // 処方の確定だけでは「診察中」のまま（4.2 の注）

        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(r.S.Physician, recordId, r.PatientId, r.EncounterId, revision)).StatusCode);
        Assert.Equal("examination_finished", await StatusAsync(r.EncounterId));
        Assert.Equal("fulfilled", await AppointmentStatusAsync(r.AppointmentId!));
    }

    // ======================= RL-12：同時の操作 =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-157")]
    public async Task RL12_a_revert_racing_a_staff_send_never_leaves_a_billing_row_on_an_in_examination_encounter()
    {
        var s = await SetUpReceptionAsync();
        var reverted = 0L;
        for (var i = 1; i <= 4; i++)
        {
            var r = await Ready431Async(setup: s, person: i, link: false);
            var body = RevertBody(r.PatientId, "examination_finished", "in_examination", await SequenceAsync(r.EncounterId));

            var results = await Task.WhenAll(RevertAsync(s.Physician, r.EncounterId, body), SubmitAsync(s.Clerk, r.EncounterId, r.PatientId));

            var status = await StatusAsync(r.EncounterId);
            var rows = await SubmissionsOfAsync(r.EncounterId);
            var where = $"{i} 件目（戻し {(int)results[0].StatusCode}・送信 {(int)results[1].StatusCode}）";
            Assert.True(status is "in_examination" or "awaiting_billing", $"{where}：状態が {status}");
            if (status == "in_examination")
            {
                Assert.True(rows.Count == 0, $"{where}：診察中に戻ったのに送信の行がある");
                Assert.Equal(HttpStatusCode.OK, results[0].StatusCode);
                reverted++;
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, results[0].StatusCode); // encounter-status-changed か revert-blocked-by-billing
            }

            Assert.Equal(reverted, await ManualRevertsAsync(s.Tenant)); // 戻しの行は「診察中」に戻った受付の数だけ
        }
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-157")]
    public async Task RL12_a_revert_racing_the_auto_send_round_never_leaves_an_unfinished_job_on_in_examination_and_never_blocks_the_job_by_the_revert()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        for (var i = 1; i <= 4; i++)
        {
            var r = await FinalizedAsync(s, i);
            var body = RevertBody(r.PatientId, "examination_finished", "in_examination", await SequenceAsync(r.EncounterId));

            var reverting = RevertAsync(s.Physician, r.EncounterId, body);
            var round = RoundAsync(s);
            await Task.WhenAll(reverting, round);
            var revert = await reverting;

            var status = await StatusAsync(r.EncounterId);
            var job = await JobAsync(r.EncounterId);
            var outcome = await JobOutcomeAsync(r.EncounterId);
            var where = $"{i} 件目（戻し {(int)revert.StatusCode}、状態 {status}、仕事 {(job is null ? "なし" : outcome?.Outcome ?? "終わりなし")}）";
            if (status == "in_examination")
            {
                Assert.True(job is null, $"{where}：診察中に戻ったのに仕事がある（4.3）");
                Assert.Empty(await SubmissionsOfAsync(r.EncounterId));
            }
            else
            {
                Assert.NotEqual(HttpStatusCode.OK, revert.StatusCode);
            }

            Assert.False(outcome is { Outcome: "blocked", Code: "encounter-not-finished" }, $"{where}：仕事が戻しのせいで blocked に終わった");
        }
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-163")]
    public async Task RL12_a_revert_racing_a_record_finalize_keeps_state_and_transitions_consistent_and_no_finalized_record_on_accepted()
    {
        var s = await SetUpReceptionAsync();
        for (var i = 1; i <= 4; i++)
        {
            var (e, p) = await AcceptedAsync(s, i);
            await StartOkAsync(s.Physician, e, p);
            var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p);
            revision = await SaveOkAsync(s.Physician, recordId, p, e, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
            var body = RevertBody(p, "in_examination", "accepted", await SequenceAsync(e));

            await Task.WhenAll(RevertAsync(s.Clerk, e, body), FinalizeAsync(s.Physician, recordId, p, e, revision));

            var status = await StatusAsync(e);
            var last = await LastTransitionAsync(e);
            Assert.Equal(status, last["to_status"]); // いまの状態 = 最後の遷移の行き先
            Assert.Equal(await TransitionsAsync(e), await SequenceAsync(e)); // 番号が欠けない
            var finalized = Convert.ToInt64(await ScalarAdminAsync(
                "SELECT count(*) FROM records.record_version v JOIN records.clinical_record c ON c.tenant_id = v.tenant_id AND c.id = v.record_id WHERE c.encounter_id = @e",
                ("e", Guid.Parse(e))), System.Globalization.CultureInfo.InvariantCulture);
            if (status is "accepted" or "pre_examined") Assert.Equal(0L, finalized); // 4.3 の4
        }
    }

    // ======================= RL-17：戻した後にもう一度進める =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL17_after_a_revert_and_a_new_start_the_start_reply_names_the_latest_starter_and_time()
    {
        var s = await SetUpReceptionAsync();
        var (second, secondStaff) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var (e, p) = await AcceptedAsync(s, 1);
        await StartOkAsync(s.Physician, e, p);
        await RevertOkAsync(s.Clerk, e, p, "accepted");

        var restarted = await OkJsonAsync(await StartAsync(second, e, p), "もう一度の診察開始");
        var again = await OkJsonAsync(await StartAsync(s.Physician, e, p), "既に診察中の受付への診察開始"); // 既に診察中：最も新しい開始の医師と時刻を返す

        Assert.Equal(secondStaff.StaffId.ToString(), (string?)restarted["startedBy"]?["staffId"]);
        Assert.False((bool)again["startedNow"]!);
        Assert.Equal(secondStaff.StaffId.ToString(), (string?)again["startedBy"]?["staffId"]);
        Assert.Equal(restarted["startedAt"]!.GetValue<DateTimeOffset>(), again["startedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(2L, Convert.ToInt64(await ScalarAdminAsync(
            "SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @e AND cause = 'examination_started'", ("e", Guid.Parse(e))), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-157")]
    public async Task RL17_reverting_before_the_job_exists_makes_no_job_while_in_examination_and_finalizing_again_creates_one_that_sends()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1); // 患者番号の対応あり・持ち主 zero（送れば受理）
        await RevertOkAsync(s.Physician, r.EncounterId, r.PatientId, "in_examination"); // 一回りの前に戻す

        await RoundAsync(s);
        Assert.Null(await JobAsync(r.EncounterId)); // 戻した間の一回りでは作らない
        var revertedAt = AsOffset((await LastTransitionAsync(r.EncounterId))["changed_at"]);

        await RefinishAsync(s.Physician, r.EncounterId, r.PatientId);
        await RoundAsync(s);

        var job = await JobAsync(r.EncounterId) ?? throw new Xunit.Sdk.XunitException("確定し直した後に仕事ができない");
        Assert.True(AsOffset(job["detected_at"]) >= revertedAt);
        Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "visit_registration");
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-157")]
    public async Task RL17_reverting_after_a_blocked_job_and_finalizing_again_makes_no_new_job_and_the_list_keeps_the_old_result()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var v = await FinalizedVisitAsync(s, 1, NewNumber(), link: false);
        await RoundAsync(s);
        Assert.Equal("blocked", (await JobOutcomeAsync(v.EncounterId))?.Outcome);
        var jobId = (await JobAsync(v.EncounterId))!["id"];

        await RevertOkAsync(s.Physician, v.EncounterId, v.PatientId, "in_examination");
        await RefinishAsync(s.Physician, v.EncounterId, v.PatientId);
        await RoundAsync(s);

        Assert.Equal(jobId, (await JobAsync(v.EncounterId))!["id"]); // 受付ごとに仕事は1つ（今の決まりのまま）
        Assert.Equal("blocked", (await JobOutcomeAsync(v.EncounterId))?.Outcome);
        Assert.Empty(await SubmissionsOfAsync(v.EncounterId));
        Assert.Equal("blocked", StateName(await AutoSendAsync(s.Clerk, v.EncounterId))); // 一覧の会計連携の列は終わった仕事の結果のまま
        Assert.Equal("examination_finished", await StatusAsync(v.EncounterId)); // 手で送れる状態
    }
}
