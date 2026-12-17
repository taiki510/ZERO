using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付の状態の手での戻し（#545、REQ-105 の2、リスクA）の受入試験。実装より先に、実装者とは別に qa が書いた。
/// 設計メモ docs/specs/reception-list-remaining.md の 4節（戻せる遷移の表・不変条件）、7.1・7.2（口と手順）、9節（失敗の扱い）、12.1 の RL-01〜09・19・22・23・25〜28。
/// 会計連携で止まる場面（RL-10・12・17）は <see cref="Issue545RevertBillingTests"/>。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue545RevertAcceptanceTests : Issue545Base
{
    /// <summary>from の状態の今日の受付を作る。看護師のブラウザも返す（予診に使う）。</summary>
    private async Task<(Setup S, string E, string P, Browser Nurse)> InStateAsync(string from, int person = 1)
    {
        var s = await SetUpReceptionAsync();
        var nurse = await NurseOfAsync(s);
        var (e, p) = await AcceptedAsync(s, person);
        switch (from)
        {
            case "pre_examined":
                await PreExamineAsync(nurse, e, p);
                break;
            case "in_examination_from_accepted":
                await StartOkAsync(s.Physician, e, p);
                break;
            case "in_examination_from_pre_examined":
                await PreExamineAsync(nurse, e, p);
                await StartOkAsync(s.Physician, e, p);
                break;
            case "examination_finished":
                await StartOkAsync(s.Physician, e, p);
                await FinishAsync(s.Physician, e, p);
                break;
            case "accepted":
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(from), from, null);
        }

        return (s, e, p, nurse);
    }

    // ======================= RL-01：表の4つの戻し =======================

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    [Trait("Hazard", "HZ-160")]
    [InlineData("pre_examined", "pre_examined", "accepted")]
    [InlineData("in_examination_from_accepted", "in_examination", "accepted")]
    [InlineData("in_examination_from_pre_examined", "in_examination", "pre_examined")]
    [InlineData("examination_finished", "examination_finished", "in_examination")]
    public async Task RL01_each_revert_in_the_table_moves_the_state_back_and_keeps_reason_staff_db_time_and_request_id_and_the_list_row_shows_it(string setup, string from, string to)
    {
        var (s, e, p, _) = await InStateAsync(setup);
        // 戻すのは、その戻しの権限を持つ職員（「診察終了」からは医師、それ以外は医事職員。8.1）
        var (actor, actorStaff) = from == "examination_finished"
            ? (s.Physician, s.PhysicianStaff)
            : await LoginStaffAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var before = await SequenceAsync(e);
        var transitions = await TransitionsAsync(e);
        var requestId = Guid.NewGuid();
        var dbBefore = await DbNowAsync();

        var response = await RevertAsync(actor, e, RevertBody(p, from, to, before, requestId: requestId));

        var body = await OkJsonAsync(response, "戻し");
        Assert.Equal(e, (string?)body["encounterId"]);
        Assert.Equal(to, (string?)body["status"]);
        Assert.Equal(before + 1, (long)body["statusSequence"]!);
        Assert.Equal(actorStaff.StaffId.ToString(), (string?)body["revertedBy"]?["staffId"]);
        Assert.False(string.IsNullOrEmpty((string?)body["revertedBy"]?["displayName"]));
        Assert.NotNull(body["revertedAt"]);

        // いまの状態と遷移の行（6.1）
        Assert.Equal(to, await StatusAsync(e));
        Assert.Equal(before + 1, await SequenceAsync(e));
        Assert.Equal(transitions + 1, await TransitionsAsync(e));
        var row = await LastTransitionAsync(e);
        Assert.Equal("manual_revert", row["cause"]);
        Assert.Equal(from, row["from_status"]);
        Assert.Equal(to, row["to_status"]);
        Assert.Equal(Reason, row["reason"]);
        Assert.Equal(requestId, row["request_id"]);
        Assert.Equal(actorStaff.StaffId, row["changed_by"]);
        var changedAt = AsOffset(row["changed_at"]);
        Assert.InRange(changedAt, dbBefore, await DbNowAsync()); // DB の now()（試験のホストの止まった時計ではない）

        // 一覧の行（7.1）：戻した時刻・職員・戻す前の状態、戻しの数、番号
        var listed = await RowOkAsync(s.Clerk, e);
        Assert.Equal(to, (string?)listed["status"]);
        Assert.Equal(before + 1, (long)listed["statusSequence"]!);
        var last = listed["lastManualRevert"] ?? throw new Xunit.Sdk.XunitException("lastManualRevert がない");
        Assert.Equal(changedAt, last["at"]!.GetValue<DateTimeOffset>());
        Assert.Equal(actorStaff.StaffId.ToString(), (string?)last["by"]?["staffId"]);
        Assert.Equal(from, (string?)last["from"]);
        Assert.Equal(1, (int)listed["manualRevertCount"]!);
        Assert.DoesNotContain(Reason, listed.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), StringComparison.Ordinal); // 理由は一覧に出さない（履歴で読む）
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-160")]
    public async Task RL01_after_reverting_from_examination_finished_and_finalizing_again_last_manual_revert_is_null_but_the_count_stays()
    {
        var (s, e, p, _) = await InStateAsync("examination_finished");
        await RevertOkAsync(s.Physician, e, p, "in_examination");

        await RefinishAsync(s.Physician, e, p); // 新しい記録の確定（4.2 の注）

        Assert.Equal("examination_finished", await StatusAsync(e));
        var listed = await RowOkAsync(s.Clerk, e);
        Assert.True(listed["lastManualRevert"] is null, $"確定し直した後も lastManualRevert がある：{listed["lastManualRevert"]?.ToJsonString()}");
        Assert.Equal(1, (int)listed["manualRevertCount"]!);
        Assert.Equal(1, (int)(await GetEncounterAsync(s.Clerk, e))["manualRevertCount"]!);
    }

    // ======================= RL-02：表にない組は 400 =======================

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    [InlineData("accepted", "accepted", "accepted")]
    [InlineData("accepted", "awaiting_billing", "examination_finished")]
    [InlineData("accepted", "settled", "awaiting_billing")]
    [InlineData("accepted", "cancelled", "accepted")]
    [InlineData("examination_finished", "examination_finished", "accepted")]
    [InlineData("examination_finished", "examination_finished", "pre_examined")]
    [InlineData("in_examination_from_accepted", "in_examination", "examination_finished")]
    [InlineData("pre_examined", "pre_examined", "in_examination")]
    public async Task RL02_reverts_outside_the_table_are_400_revert_not_defined_and_write_nothing(string setup, string from, string to)
    {
        var (s, e, p, _) = await InStateAsync(setup);
        var written = await WrittenByRevertAsync(s.Tenant, e);
        var denials = await DenialsAsync(s.Tenant);
        var status = await StatusAsync(e);

        var response = await RevertAsync(s.Physician, e, RevertBody(p, from, to, await SequenceAsync(e)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "revert-not-defined");
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal(denials, await DenialsAsync(s.Tenant)); // 400 は拒否の記録も積まない（7.2 の手順1）
        Assert.Equal(status, await StatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-129")]
    public async Task RL02_a_real_awaiting_billing_encounter_cannot_be_reverted_and_its_list_row_has_no_revert()
    {
        var r = await Ready431Async(); // 来院を送って受理（会計待ち）
        Assert.Equal("awaiting_billing", await StatusAsync(r.EncounterId));
        var written = await WrittenByRevertAsync(r.S.Tenant, r.EncounterId);

        await AssertProblemAsync(await RevertNowAsync(r.S.Physician, r.EncounterId, r.PatientId, "examination_finished"), HttpStatusCode.BadRequest, "revert-not-defined");
        // 古い画面が「診察終了」と思って送っても、状態の照らしで止まる
        await AssertProblemAsync(await RevertAsync(r.S.Physician, r.EncounterId, RevertBody(r.PatientId, "examination_finished", "in_examination", await SequenceAsync(r.EncounterId))),
            HttpStatusCode.Conflict, "encounter-status-changed");

        Assert.Equal(written, await WrittenByRevertAsync(r.S.Tenant, r.EncounterId));
        Assert.Equal("awaiting_billing", await StatusAsync(r.EncounterId));
        Assert.Null((await RowOkAsync(r.S.Clerk, r.EncounterId))["revert"]);
        Assert.Null((await GetEncounterAsync(r.S.Clerk, r.EncounterId))["revert"]);
    }

    // ======================= RL-03：診察中の戻す先はサーバーが決める =======================

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-163")]
    [InlineData("in_examination_from_accepted", "accepted", "pre_examined")]
    [InlineData("in_examination_from_pre_examined", "pre_examined", "accepted")]
    public async Task RL03_in_examination_reverts_to_the_state_just_before_starting_and_a_different_to_status_is_409_revert_target_changed(string setup, string expected, string other)
    {
        var (s, e, p, _) = await InStateAsync(setup);
        Assert.Equal(expected, RevertToOf(await RowOkAsync(s.Clerk, e)));
        Assert.Equal(expected, RevertToOf(await GetEncounterAsync(s.Clerk, e)));
        var written = await WrittenByRevertAsync(s.Tenant, e);

        var wrong = await RevertAsync(s.Clerk, e, RevertBody(p, "in_examination", other, await SequenceAsync(e)));

        await AssertProblemAsync(wrong, HttpStatusCode.Conflict, "revert-target-changed");
        Assert.Equal(expected, CurrentTargetOf((await JsonOf(wrong))!));
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));

        var right = await OkJsonAsync(await RevertAsync(s.Clerk, e, RevertBody(p, "in_examination", expected, await SequenceAsync(e))), "正しい戻す先の戻し");
        Assert.Equal(expected, (string?)right["status"]);
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL03_after_revert_and_restart_the_target_is_taken_from_the_latest_examination_started()
    {
        // 予診済み → 診察中 → （戻す）予診済み → 受付済みへ戻す → 診察中：最も新しい開始は「受付済み」から
        var (s, e, p, _) = await InStateAsync("in_examination_from_pre_examined");
        await RevertOkAsync(s.Clerk, e, p, "pre_examined");
        await RevertOkAsync(s.Clerk, e, p, "accepted");
        await StartOkAsync(s.Physician, e, p);

        Assert.Equal("accepted", RevertToOf(await RowOkAsync(s.Clerk, e)));
        await AssertProblemAsync(await RevertNowAsync(s.Clerk, e, p, "pre_examined"), HttpStatusCode.Conflict, "revert-target-changed");
        Assert.Equal("accepted", (string?)(await RevertOkAsync(s.Clerk, e, p, "accepted"))["status"]);
    }

    // ======================= RL-04：一度「診察終了」に進んだ受付は「診察中」より前へ戻らない =======================

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-163")]
    [InlineData("accepted")]
    [InlineData("pre_examined")]
    public async Task RL04_an_in_examination_encounter_that_once_reached_examination_finished_cannot_go_back_further(string to)
    {
        var (s, e, p, _) = await InStateAsync("examination_finished");
        await RevertOkAsync(s.Physician, e, p, "in_examination");
        Assert.Null((await RowOkAsync(s.Clerk, e))["revert"]);
        Assert.Null((await GetEncounterAsync(s.Physician, e))["revert"]);
        var written = await WrittenByRevertAsync(s.Tenant, e);

        var response = await RevertNowAsync(s.Physician, e, p, to);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "revert-not-allowed");
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal("in_examination", await StatusAsync(e));
    }

    // ======================= RL-05：権限 =======================

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse, "pre_examined", "accepted", true)]
    [InlineData(Role.Nurse, "in_examination_from_accepted", "accepted", true)]
    [InlineData(Role.Clerk, "pre_examined", "accepted", true)]
    [InlineData(Role.Clerk, "in_examination_from_accepted", "accepted", true)]
    [InlineData(Role.Physician, "pre_examined", "accepted", true)]
    [InlineData(Role.Physician, "in_examination_from_accepted", "accepted", true)]
    [InlineData(Role.Physician, "examination_finished", "in_examination", true)]
    [InlineData(Role.Nurse, "examination_finished", "in_examination", false)]
    [InlineData(Role.Clerk, "examination_finished", "in_examination", false)]
    [InlineData(Role.Dietitian, "pre_examined", "accepted", false)]
    [InlineData(Role.Dietitian, "in_examination_from_accepted", "accepted", false)]
    [InlineData(Role.Admin, "in_examination_from_accepted", "accepted", false)]
    [InlineData(Role.Admin, "examination_finished", "in_examination", false)]
    public async Task RL05_who_may_revert_follows_the_table_and_a_refusal_is_403_with_a_denial_record(Role role, string setup, string to, bool allowed)
    {
        var (s, e, p, _) = await InStateAsync(setup);
        var (actor, _) = await LoginStaffAsync(s.Tenant, "test-user-51", "架空 職員五", role);
        var written = await WrittenByRevertAsync(s.Tenant, e);
        var denials = await DenialsAsync(s.Tenant);
        var status = await StatusAsync(e);

        var response = await RevertNowAsync(actor, e, p, to);

        if (allowed)
        {
            await OkJsonAsync(response, $"{role} の戻し");
            Assert.Equal(to, await StatusAsync(e));
            return;
        }

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        if (role is Role.Nurse or Role.Clerk) // 端点は通り（appointment.manage を持つ）、表の権限で止まる（7.2 の手順2）
            Assert.Contains(Problem("revert-not-permitted"), await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(denials + 1, await DenialsAsync(s.Tenant));
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal(status, await StatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL05_the_denial_record_for_a_refused_revert_has_no_patient_id()
    {
        var (s, e, p, _) = await InStateAsync("examination_finished");
        var nurse = await NurseOfAsync(s, "test-user-32");

        Assert.Equal(HttpStatusCode.Forbidden, (await RevertNowAsync(nurse, e, p, "in_examination")).StatusCode);

        var rows = await RowsAdminAsync("SELECT to_jsonb(d)::text AS j FROM access.authorization_denial d WHERE d.tenant_id = @t", ("t", s.Tenant.Id));
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.DoesNotContain(p, (string)r["j"]!, StringComparison.OrdinalIgnoreCase)); // 受付を読む前の判定（7.2 の手順2）
    }

    // ======================= RL-06：別の医療機関 =======================

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task RL06_another_clinics_encounter_is_404_with_the_same_body_as_a_missing_id_and_nothing_changes()
    {
        var (a, e, p, _) = await InStateAsync("in_examination_from_accepted");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var written = await WrittenByRevertAsync(a.Tenant, e);
        var seq = await SequenceAsync(e);

        var foreign = await RevertAsync(b.Clerk, e, RevertBody(p, "in_examination", "accepted", seq));
        var missing = await RevertAsync(b.Clerk, Guid.NewGuid().ToString(), RevertBody(p, "in_examination", "accepted", seq));
        var foreignGet = await b.Clerk.GetAsync($"{Enc}/{e}");
        var foreignHistory = await HistoryAsync(b.Clerk, e);
        var missingHistory = await HistoryAsync(b.Clerk, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.NotFound, foreignGet.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignHistory.StatusCode);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreignHistory.Content.ReadAsStringAsync(Ct), await missingHistory.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(written, await WrittenByRevertAsync(a.Tenant, e));
        Assert.Equal(0L, await ManualRevertsAsync(b.Tenant));
    }

    // ======================= RL-07：別の患者 =======================

    [Fact]
    [Trait("Req", "REQ-301-1")]
    [Trait("Hazard", "HZ-162")]
    public async Task RL07_a_patient_id_of_another_patient_in_the_same_clinic_is_409_record_context_mismatch_and_writes_nothing()
    {
        var (s, e, _, _) = await InStateAsync("in_examination_from_accepted");
        var (otherE, otherP) = await AcceptedAsync(s, 2); // 同じ医療機関の別の患者（受付もある）
        var written = await WrittenByRevertAsync(s.Tenant, e);
        var otherWritten = await WrittenByRevertAsync(s.Tenant, otherE);

        var response = await RevertAsync(s.Clerk, e, RevertBody(otherP, "in_examination", "accepted", await SequenceAsync(e)));

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal(otherWritten, await WrittenByRevertAsync(s.Tenant, otherE));
        Assert.Equal("in_examination", await StatusAsync(e));
        Assert.Equal("accepted", await StatusAsync(otherE));
    }

    // ======================= RL-08：古い画面 =======================

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-162")]
    [InlineData("from")]
    [InlineData("sequence")]
    [InlineData("advanced_by_another")]
    public async Task RL08_a_stale_from_status_or_sequence_is_409_encounter_status_changed_with_only_the_current_state_and_no_identity(string stale)
    {
        var s = await SetUpReceptionAsync();
        var nurse = await NurseOfAsync(s);
        var body = Distinct(7);
        var patient = await RegisterOkAsync(s.Clerk, body);
        var e = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        await PreExamineAsync(nurse, e, patient.Id);
        var seen = await SequenceAsync(e); // 画面が見た「予診済み」の番号
        JsonObject request;
        switch (stale)
        {
            case "from":
                request = RevertBody(patient.Id, "in_examination", "pre_examined", seen);
                break;
            case "sequence":
                request = RevertBody(patient.Id, "pre_examined", "accepted", seen + 1);
                break;
            default:
                await StartOkAsync(s.Physician, e, patient.Id); // 別の職員が先に進めた
                request = RevertBody(patient.Id, "pre_examined", "accepted", seen);
                break;
        }

        var status = await StatusAsync(e);
        var written = await WrittenByRevertAsync(s.Tenant, e);

        var response = await RevertAsync(s.Clerk, e, request);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-status-changed");
        var text = await response.Content.ReadAsStringAsync(Ct);
        var json = JsonNode.Parse(text)!;
        Assert.Equal(status, (string?)json["status"]);
        Assert.Equal(await SequenceAsync(e), (long)json["statusSequence"]!);
        Assert.DoesNotContain((string)body["name"]!, text, StringComparison.Ordinal); // 生の本文で照らす（lessons）
        Assert.DoesNotContain((string)body["nameKana"]!, text, StringComparison.Ordinal);
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal(status, await StatusAsync(e));
    }

    // ======================= RL-09：二重に送った =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL09_resending_the_same_request_id_returns_the_same_result_and_adds_no_row()
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_accepted");
        var body = RevertBody(p, "in_examination", "accepted", await SequenceAsync(e));
        var first = await OkJsonAsync(await RevertAsync(s.Clerk, e, body), "1回目");
        var written = await WrittenByRevertAsync(s.Tenant, e);

        var again = await OkJsonAsync(await RevertAsync(s.Clerk, e, (JsonObject)body.DeepClone()), "送り直し");

        Assert.Equal((string?)first["status"], (string?)again["status"]);
        Assert.Equal((long)first["statusSequence"]!, (long)again["statusSequence"]!);
        Assert.Equal(first["revertedAt"]!.GetValue<DateTimeOffset>(), again["revertedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal((string?)first["revertedBy"]?["staffId"], (string?)again["revertedBy"]?["staffId"]);
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e)); // 行も監査も足さない（RL-28）
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL09_resending_with_spaces_around_the_same_reason_is_the_same_request()
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_accepted");
        var body = RevertBody(p, "in_examination", "accepted", await SequenceAsync(e));
        await OkJsonAsync(await RevertAsync(s.Clerk, e, body), "1回目");
        var written = await WrittenByRevertAsync(s.Tenant, e);
        var spaced = (JsonObject)body.DeepClone();
        spaced["reason"] = "　" + Reason + " "; // 正規化した後に同じ理由（7.2 の手順5）

        await OkJsonAsync(await RevertAsync(s.Clerk, e, spaced), "空白つきの送り直し");

        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
    }

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [InlineData("reason")]
    [InlineData("another_encounter")]
    [InlineData("to")]
    public async Task RL09_the_same_request_id_with_a_different_reason_target_or_encounter_is_409_request_id_reused(string change)
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_pre_examined");
        var requestId = Guid.NewGuid();
        var body = RevertBody(p, "in_examination", "pre_examined", await SequenceAsync(e), requestId: requestId);
        await OkJsonAsync(await RevertAsync(s.Clerk, e, body), "1回目");
        var (e2, p2) = await AcceptedAsync(s, 2);
        await StartOkAsync(s.Physician, e2, p2);
        var written = await WrittenByRevertAsync(s.Tenant, e);
        var written2 = await WrittenByRevertAsync(s.Tenant, e2);

        HttpResponseMessage response = change switch
        {
            "reason" => await RevertAsync(s.Clerk, e, RevertBody(p, "in_examination", "pre_examined", (long)body["expectedSequence"]!, "架空の理由：別の理由", requestId)),
            "to" => await RevertAsync(s.Clerk, e, RevertBody(p, "in_examination", "accepted", (long)body["expectedSequence"]!, Reason, requestId)),
            _ => await RevertAsync(s.Clerk, e2, RevertBody(p2, "in_examination", "accepted", await SequenceAsync(e2), Reason, requestId)),
        };

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal(written2, await WrittenByRevertAsync(s.Tenant, e2));
        Assert.Equal("in_examination", await StatusAsync(e2));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL09_the_same_request_id_by_another_staff_member_is_a_separate_request()
    {
        // 鍵は職員ごと（6.1 の一意の索引 (tenant_id, changed_by, request_id)）。別の職員が偶然同じ値を使っても、互いの結果を返さない
        var (s, e, p, _) = await InStateAsync("in_examination_from_pre_examined");
        var requestId = Guid.NewGuid();
        await OkJsonAsync(await RevertAsync(s.Clerk, e, RevertBody(p, "in_examination", "pre_examined", await SequenceAsync(e), requestId: requestId)), "医事職員の戻し");
        var nurse = await NurseOfAsync(s, "test-user-33");

        var response = await RevertAsync(nurse, e, RevertBody(p, "pre_examined", "accepted", await SequenceAsync(e), requestId: requestId));

        await OkJsonAsync(response, "看護師の戻し");
        Assert.Equal("accepted", await StatusAsync(e));
        Assert.Equal(2L, await ManualRevertsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL09_two_simultaneous_sends_with_the_same_request_id_make_one_row_and_both_get_the_same_result()
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_accepted");
        var body = RevertBody(p, "in_examination", "accepted", await SequenceAsync(e));
        var transitions = await TransitionsAsync(e);

        var results = await Task.WhenAll(RevertAsync(s.Clerk, e, body), RevertAsync(s.Clerk, e, (JsonObject)body.DeepClone()));

        var bodies = new List<JsonNode>();
        foreach (var r in results) bodies.Add(await OkJsonAsync(r, "同時の送信"));
        Assert.Equal((long)bodies[0]["statusSequence"]!, (long)bodies[1]["statusSequence"]!);
        Assert.Equal(bodies[0]["revertedAt"]!.GetValue<DateTimeOffset>(), bodies[1]["revertedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(transitions + 1, await TransitionsAsync(e));
        Assert.Equal(1L, await CountAuditAsync(s.Tenant, "reception.status_reverted", p));
    }

    // ======================= RL-19：一覧の revert と操作の答えが同じ =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-162")]
    public async Task RL19_the_list_rows_revert_matches_what_the_operation_answers()
    {
        var s = await SetUpReceptionAsync();
        var nurse = await NurseOfAsync(s);
        var (accepted, pa) = await AcceptedAsync(s, 1);
        var (preExamined, pb) = await AcceptedAsync(s, 2);
        await PreExamineAsync(nurse, preExamined, pb);
        var (inExam, pc) = await AcceptedAsync(s, 3);
        await StartOkAsync(s.Physician, inExam, pc);
        var (finished, pd) = await AcceptedAsync(s, 4);
        await FinishAsync(s.Physician, finished, pd);
        var (reverted, pe) = await AcceptedAsync(s, 5);
        await FinishAsync(s.Physician, reverted, pe);
        await RevertOkAsync(s.Physician, reverted, pe, "in_examination");
        var (cancelled, pf) = await AcceptedAsync(s, 6);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, cancelled, pf, "架空の理由")).StatusCode);

        var list = await ListAsync(s.Physician);
        var expected = new (string E, string P, string? To, string? Operation)[]
        {
            (accepted, pa, null, null),
            (preExamined, pb, "accepted", "appointment.manage"),
            (inExam, pc, "accepted", "appointment.manage"),
            (finished, pd, "in_examination", "record.physician.write"),
            (reverted, pe, null, null),
            (cancelled, pf, null, null),
        };
        foreach (var (e, _, to, operation) in expected)
        {
            var row = RowOf(list, e)!;
            Assert.Equal(to, RevertToOf(row));
            Assert.Equal(operation, (string?)row["revert"]?["operation"]);
            if (to is not null) Assert.Null(BlockedByOf(row));
        }

        foreach (var (e, p, to, _) in expected)
        {
            var status = await StatusAsync(e);
            if (to is not null)
            {
                await OkJsonAsync(await RevertAsync(s.Physician, e, RevertBody(p, status, to, await SequenceAsync(e))), $"{status} の行の revert のとおりの戻し");
                continue;
            }

            // revert が null の行：どの戻す先を送っても通らない（400 か 409）
            foreach (var guess in new[] { "accepted", "pre_examined", "in_examination" })
            {
                var response = await RevertAsync(s.Physician, e, RevertBody(p, status, guess, await SequenceAsync(e)));
                Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict, $"{status} の行（revert が null）で {guess} への戻しが {(int)response.StatusCode}");
            }

            Assert.Equal(status, await StatusAsync(e));
        }
    }

    // ======================= RL-22：今日の受付だけ =======================

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-159")]
    [InlineData("pre_examined", "pre_examined", "accepted")]
    [InlineData("in_examination_from_accepted", "in_examination", "accepted")]
    [InlineData("examination_finished", "examination_finished", "in_examination")]
    public async Task RL22_a_past_days_encounter_cannot_be_reverted_409_revert_not_today_and_its_revert_is_null(string setup, string from, string to)
    {
        var (s, e, p, _) = await InStateAsync(setup);
        await MoveToPastAsync(e);
        var written = await WrittenByRevertAsync(s.Tenant, e);

        var response = await RevertAsync(s.Physician, e, RevertBody(p, from, to, await SequenceAsync(e)));

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "revert-not-today");
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal(from, await StatusAsync(e));
        var one = await GetEncounterAsync(s.Physician, e); // 1件の受付の口は日付を問わずに読める
        Assert.Null(one["revert"]);
        Assert.Null(one["openWork"]);
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-159")]
    public async Task RL22_a_revert_saved_yesterday_resent_today_with_the_same_request_id_returns_200_and_the_same_result()
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_accepted");
        var body = RevertBody(p, "in_examination", "accepted", await SequenceAsync(e));
        var first = await OkJsonAsync(await RevertAsync(s.Clerk, e, body), "1回目");
        await MoveToPastAsync(e); // 1回目が保存された後に日をまたいだ（診療日を前の日にして作る）
        var written = await WrittenByRevertAsync(s.Tenant, e);

        var again = await OkJsonAsync(await RevertAsync(s.Clerk, e, (JsonObject)body.DeepClone()), "日をまたいだ送り直し"); // 手順5（送り直し）が5a（日付）より先

        Assert.Equal((long)first["statusSequence"]!, (long)again["statusSequence"]!);
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
    }

    // ======================= RL-23：記録・処方がすべて取消された受付の戻し（ADR-0037 の見直し） =======================

    private static async Task VoidRecordApiAsync(Browser physician, string recordId, string versionId, string patientId, string encounterId)
    {
        var response = await physician.PostAsync($"/api/records/{recordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionId"] = versionId,
            ["reason"] = "架空の理由：別の患者の受付に書いた",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"記録の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static async Task CancelRxApiAsync(Browser physician, string rx, string version, string patientId, string encounterId)
    {
        var response = await physician.PostAsync($"/api/prescriptions/{rx}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionId"] = version,
            ["cause"] = "mixup", ["reason"] = "架空の理由：別の患者の受付に確定した",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"処方の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-101-8")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL23_a_finished_encounter_whose_records_and_prescriptions_are_all_voided_can_be_reverted_and_keeps_both_marks_while_in_examination()
    {
        var r = await Ready431Async(link: false); // 処方1件と記録を確定した「診察終了」。会計連携には何も送っていない
        var rx = r.R.Prescriptions[0];
        await VoidRecordApiAsync(r.S.Physician, r.RecordId, r.RecordVersionId, r.PatientId, r.EncounterId);
        await CancelRxApiAsync(r.S.Physician, rx.PrescriptionId, rx.VersionId, r.PatientId, r.EncounterId);
        var before = await RowOkAsync(r.S.Clerk, r.EncounterId);
        Assert.True((bool)before["recordsAllVoided"]!);
        Assert.True((bool)before["prescriptionsAllCancelled"]!);

        await RevertOkAsync(r.S.Physician, r.EncounterId, r.PatientId, "in_examination");

        var after = await RowOkAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("in_examination", (string?)after["status"]);
        Assert.True((bool)after["recordsAllVoided"]!, "戻した「診察中」で「記録はすべて取消」が消えた（4.5 の2）");
        Assert.True((bool)after["prescriptionsAllCancelled"]!, "戻した「診察中」で「処方はすべて取消」が消えた（4.5 の2）");
        Assert.True((bool)(await GetEncounterAsync(r.S.Physician, r.EncounterId))["everExaminationFinished"]!);

        // 生きている記録・処方がなければ受付を取り消せる（4.5 の3）
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由：来院していない患者の受付")).StatusCode);
        Assert.Equal("cancelled", await StatusAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL23_a_reverted_in_examination_with_a_live_record_cannot_be_cancelled()
    {
        var (s, e, p, _) = await InStateAsync("examination_finished");
        await RevertOkAsync(s.Physician, e, p, "in_examination");

        var response = await CancelAsync(s.Clerk, e, p, "架空の理由");

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-has-records");
        Assert.Equal("in_examination", await StatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL23_an_in_examination_that_never_finished_does_not_show_prescriptions_all_cancelled_and_ever_finished_is_false()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var (e, p) = await AcceptedAsync(s, 1);
        await StartOkAsync(s.Physician, e, p);
        var rx = await FinalizedRxAsync(s, e, p, OnceLine(m));
        await CancelRxApiAsync(s.Physician, rx.PrescriptionId, rx.VersionId, p, e); // 診察の途中で処方をすべて取消した

        var row = await RowOkAsync(s.Clerk, e);
        Assert.False(row["prescriptionsAllCancelled"]?.GetValue<bool>() ?? false, "戻したことのない「診察中」に「処方はすべて取消」が出た");
        Assert.False(row["recordsAllVoided"]?.GetValue<bool>() ?? false);
        Assert.False((bool)(await GetEncounterAsync(s.Physician, e))["everExaminationFinished"]!);

        // 診察の途中で戻した受付も偽（revert が null の状態でも返る）
        await RevertOkAsync(s.Clerk, e, p, "accepted");
        var one = await GetEncounterAsync(s.Physician, e);
        Assert.Null(one["revert"]);
        Assert.False((bool)one["everExaminationFinished"]!);
        Assert.Equal(1, (int)one["manualRevertCount"]!);
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL23_ever_examination_finished_stays_true_on_a_past_day_where_revert_is_null()
    {
        var (s, e, p, _) = await InStateAsync("examination_finished");
        await RevertOkAsync(s.Physician, e, p, "in_examination");
        await MoveToPastAsync(e);

        var one = await GetEncounterAsync(s.Physician, e);

        Assert.Null(one["revert"]);
        Assert.True((bool)one["everExaminationFinished"]!); // 他のモジュールの状態に頼らず、遷移の履歴だけで決まる
    }

    // ======================= RL-25：受付に残るもの =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL25_open_work_lists_kinds_states_and_counts_on_the_encounter_and_on_the_revert_and_reverting_discards_nothing()
    {
        // 「診察中」の受付に、医師の記録の下書き・処方の下書き・確定した処方・破棄した処方の下書きを置き、受付済みへ戻す。
        // 同じ医療機関の別の患者の受付（確定した記録と処方）は数えない。予診は下の試験、確定した医師の記録は「診察終了」から戻す試験（RL25_a_finished…）で確かめる。
        var r = await Ready431Async(link: false); // 別の患者の「診察終了」の受付（確定した記録・処方1件）
        var s = r.S;
        var tables = await OrdersAndRecordsRowsAsync(s);

        var fresh = await AcceptedAsync(s, 10);
        await StartOkAsync(s.Physician, fresh.EncounterId, fresh.PatientId);
        var (draftRecord, _) = await CreateDraftOkAsync(s.Physician, fresh.EncounterId, fresh.PatientId);
        await DraftRxAsync(s, fresh.EncounterId, fresh.PatientId, OnceLine(r.R.M));
        await FinalizedRxAsync(s, fresh.EncounterId, fresh.PatientId, OnceLine(r.R.M));
        var discarded = await DraftRxAsync(s, fresh.EncounterId, fresh.PatientId, OnceLine(r.R.M));
        await DiscardRxDraftAsync(s, discarded.PrescriptionId, fresh.PatientId, fresh.EncounterId, discarded.Revision); // 破棄したものは数えない

        var one = await GetEncounterAsync(s.Physician, fresh.EncounterId);
        Assert.Equal("accepted", RevertToOf(one));
        Assert.Equal("clinical_record/draft=1,prescription/draft=1,prescription/finalized=1", OpenWorkOf(one));
        AssertOpenWorkHasOnlyKindStateCount(one);
        var tablesBefore = await OrdersAndRecordsRowsAsync(s);

        var revertedBody = await RevertOkAsync(s.Physician, fresh.EncounterId, fresh.PatientId, "accepted");

        Assert.Equal("clinical_record/draft=1,prescription/draft=1,prescription/finalized=1", OpenWorkOf(revertedBody));
        AssertOpenWorkHasOnlyKindStateCount(revertedBody);
        Assert.Equal(tablesBefore, await OrdersAndRecordsRowsAsync(s)); // 戻しは何も破棄・取消しない（4.4）
        Assert.NotEqual(tables, tablesBefore); // 比べが空振りしていない（準備で行が増えている）
        Assert.Equal(1L, Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(draftRecord))), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL25_a_finished_encounter_shows_its_finalized_record_and_prescription_before_and_after_the_revert()
    {
        var r = await Ready431Async(link: false); // 確定した医師の記録1件・確定した処方1件の「診察終了」
        var tablesBefore = await OrdersAndRecordsRowsAsync(r.S);

        var one = await GetEncounterAsync(r.S.Physician, r.EncounterId);
        Assert.Equal("clinical_record/finalized=1,prescription/finalized=1", OpenWorkOf(one));

        var reverted = await RevertOkAsync(r.S.Physician, r.EncounterId, r.PatientId, "in_examination");

        Assert.Equal("clinical_record/finalized=1,prescription/finalized=1", OpenWorkOf(reverted));
        Assert.Equal(tablesBefore, await OrdersAndRecordsRowsAsync(r.S));
        // 戻した「診察中」は一度「診察終了」に進んだので revert が null で、openWork も null（他のモジュールを呼ばない。7.1）
        var after = await GetEncounterAsync(r.S.Physician, r.EncounterId);
        Assert.Null(after["revert"]);
        Assert.Null(after["openWork"]);
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL25_a_preinterview_left_on_a_pre_examined_encounter_is_counted_and_survives_the_revert()
    {
        var (s, e, p, nurse) = await InStateAsync("pre_examined");
        var (otherE, otherP) = await AcceptedAsync(s, 2);
        await PreExamineAsync(nurse, otherE, otherP); // 別の患者の予診は数えない

        var one = await GetEncounterAsync(nurse, e);
        Assert.Equal("preinterview/finalized=1", OpenWorkOf(one));

        var reverted = await RevertOkAsync(nurse, e, p, "accepted");

        Assert.Equal("preinterview/finalized=1", OpenWorkOf(reverted));
        Assert.Equal(1L, Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM records.preinterview WHERE encounter_id = @e", ("e", Guid.Parse(e))), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL25_an_encounter_with_nothing_left_returns_an_empty_open_work_not_null()
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_accepted");

        var one = await GetEncounterAsync(s.Clerk, e);
        Assert.Equal("", OpenWorkOf(one)); // 戻せる受付の openWork は空の並び（null は「戻せない」の意味）

        var reverted = await RevertOkAsync(s.Clerk, e, p, "accepted");
        Assert.Equal("", OpenWorkOf(reverted));
    }

    private static void AssertOpenWorkHasOnlyKindStateCount(JsonNode holder)
    {
        foreach (var item in holder["openWork"]!.AsArray())
            Assert.Equal(["count", "kind", "state"], item!.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray()); // 中身・患者の値・書き手を返さない
    }

    private static async Task DiscardRxDraftAsync(Setup s, string rx, string patientId, string encounterId, int revision)
    {
        var response = await s.Physician.PostAsync($"/api/prescriptions/{rx}/discard", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision, ["versionNumber"] = 1, ["attemptNumber"] = 1,
        });
        Assert.True(response.IsSuccessStatusCode, $"処方の下書きの破棄が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>記録・処方の表の行の数（戻しで変わらないことの確かめ）。</summary>
    private async Task<long[]> OrdersAndRecordsRowsAsync(Setup s) =>
    [
        await CountRecordsAsync(s.Tenant),
        await CountVersionsAsync(s.Tenant),
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM orders.prescription WHERE tenant_id = @t", ("t", s.Tenant.Id)), System.Globalization.CultureInfo.InvariantCulture),
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM orders.prescription_version WHERE tenant_id = @t", ("t", s.Tenant.Id)), System.Globalization.CultureInfo.InvariantCulture),
    ];

    // ======================= RL-26：途中で止まった =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-704")]
    public async Task RL26_when_the_audit_cannot_be_written_the_revert_fails_and_leaves_nothing_and_a_resend_after_recovery_reverts_once()
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_accepted");
        var body = RevertBody(p, "in_examination", "accepted", await SequenceAsync(e));
        var written = await WrittenByRevertAsync(s.Tenant, e);
        await ExecAdminAsync("REVOKE INSERT ON audit.audit_entry FROM zero_app");

        HttpResponseMessage failed;
        try
        {
            failed = await RevertAsync(s.Clerk, e, body);
        }
        finally
        {
            await ExecAdminAsync("GRANT INSERT ON audit.audit_entry TO zero_app");
        }

        Assert.True((int)failed.StatusCode >= 500, $"監査が書けないのに {(int)failed.StatusCode}");
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal("in_examination", await StatusAsync(e));

        var again = await OkJsonAsync(await RevertAsync(s.Clerk, e, (JsonObject)body.DeepClone()), "直った後の送り直し");
        Assert.Equal("accepted", (string?)again["status"]);
        Assert.Equal(written[0] + 1, await TransitionsAsync(e));
        Assert.Equal(1L, await CountAuditAsync(s.Tenant, "reception.status_reverted", p));
    }

    // ======================= RL-27：入力が不正 =======================

    public static TheoryData<string> BadInputs() =>
    [
        "reason_empty", "reason_spaces", "reason_fullwidth_spaces", "reason_201", "reason_control", "reason_missing",
        "request_id_not_uuid", "patient_id_not_uuid", "sequence_zero", "sequence_negative", "sequence_text", "unknown_field",
        "from_not_a_status", "to_not_a_status",
    ];

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [MemberData(nameof(BadInputs))]
    public async Task RL27_bad_input_is_400_and_writes_no_transition_denial_or_audit(string bad)
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_accepted");
        var body = RevertBody(p, "in_examination", "accepted", await SequenceAsync(e));
        switch (bad)
        {
            case "reason_empty": body["reason"] = ""; break;
            case "reason_spaces": body["reason"] = "   "; break;
            case "reason_fullwidth_spaces": body["reason"] = "　　"; break;
            case "reason_201": body["reason"] = new string('架', 201); break;
            case "reason_control": body["reason"] = "架空の\u0007理由"; break;
            case "reason_missing": body.Remove("reason"); break;
            case "request_id_not_uuid": body["requestId"] = "not-a-uuid"; break;
            case "patient_id_not_uuid": body["patientId"] = "12345"; break;
            case "sequence_zero": body["expectedSequence"] = 0; break;
            case "sequence_negative": body["expectedSequence"] = -1; break;
            case "sequence_text": body["expectedSequence"] = "3"; break;
            case "unknown_field": body["status"] = "accepted"; break;
            case "from_not_a_status": body["fromStatus"] = "examining"; break;
            case "to_not_a_status": body["toStatus"] = "waiting"; break;
        }

        var written = await WrittenByRevertAsync(s.Tenant, e);
        var denials = await DenialsAsync(s.Tenant);
        var audits = await AuditRowsOfPatientAsync(s.Tenant, p);

        var response = await RevertAsync(s.Clerk, e, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(written, await WrittenByRevertAsync(s.Tenant, e));
        Assert.Equal(denials, await DenialsAsync(s.Tenant));
        Assert.Equal(audits, await AuditRowsOfPatientAsync(s.Tenant, p));
        Assert.Equal("in_examination", await StatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL27_a_reason_of_exactly_200_characters_after_trimming_is_accepted()
    {
        var (s, e, p, _) = await InStateAsync("in_examination_from_accepted");
        var reason = new string('架', 200);

        await OkJsonAsync(await RevertAsync(s.Clerk, e, RevertBody(p, "in_examination", "accepted", await SequenceAsync(e), " " + reason + "　")), "200文字の理由");

        Assert.Equal(reason, (await LastTransitionAsync(e))["reason"]); // 前後の空白を除いて保存する
    }

    // ======================= RL-28：監査の中身 =======================

    [Fact]
    [Trait("Req", "REQ-704-2")]
    public async Task RL28_one_status_reverted_audit_per_revert_with_the_encounters_patient_and_the_transition_as_target_and_no_reason_in_audit_or_logs()
    {
        var (s, e, p, _) = await InStateAsync("examination_finished");
        const string secret = "架空の秘匿理由：監査とログに出ない文字列";

        var body = await RevertOkAsync(s.Physician, e, p, "in_examination", secret);

        var audits = await AuditOfAsync(s.Tenant, "reception.status_reverted");
        var audit = Assert.Single(audits);
        Assert.Equal(Guid.Parse(p), audit.Patient);
        var transitionId = (Guid)(await LastTransitionAsync(e))["id"]!;
        Assert.Equal(transitionId.ToString(), audit.Target);
        Assert.False(await AuditRowsContainAsync(s.Tenant, "秘匿理由"), "監査の行に理由が入っている（REQ-704 の2）");
        AssertLogsDoNotContain("秘匿理由");
        Assert.Equal("in_examination", (string?)body["status"]);
    }
}
