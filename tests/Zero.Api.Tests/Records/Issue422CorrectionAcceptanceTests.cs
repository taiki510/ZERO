using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 確定した記録の訂正（#422、リスクA。REQ-321 の1〜6・REQ-326）の受入試験。実装より先に qa が書いた。
/// 設計メモ docs/specs/record-corrections.md の 6.0〜6.2・7.1・9節・12.1。危険事象 HZ-101（別の患者の画面のまま書く）・HZ-103（確定した記録が書き換わる）・HZ-104（二重の確定）。
/// 推測した点は <see cref="Issue422TestBase"/> の冒頭。
/// </summary>
public sealed class Issue422CorrectionAcceptanceTests : Issue422TestBase
{
    // ---------- REQ-321 の1・2・4：版の番号、古い版は書き換わらない、置き換えた版、誰が・いつ・なぜ ----------

    [Fact]
    [Trait("Req", "REQ-321-1")]
    [Trait("Req", "REQ-321-2")]
    [Trait("Req", "REQ-321-4")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ321_1_2_4_a_correction_makes_version_2_the_old_version_row_is_unchanged_and_who_when_why_are_kept()
    {
        var f = await OneFinalizedAsync("元の訴え：血圧 210/100");
        var before = await VersionRowAsync(f.VersionId);

        // 作成：版の番号が一つ大きい下書き。中身は最新の版の写し、理由は空（6.1 の手順8）
        var (versionNumber, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        Assert.Equal(2, versionNumber);
        Assert.Equal(1, revision);
        var draft = Assert.Single((await ListRecordsOkAsync(f.S.Physician, f.EncounterId))["myDrafts"]!.AsArray())!;
        Assert.Equal(f.RecordId, (string)draft["recordId"]!);
        Assert.Equal(2, (int)draft["versionNumber"]!);
        Assert.Equal(f.VersionId, (string)draft["baseVersionId"]!);
        Assert.Equal("元の訴え：血圧 210/100", (string)draft["subjective"]!);
        Assert.True(draft["correctionReason"] is null || (string?)draft["correctionReason"] is null or "");
        Assert.Equal(1L, await CountSucceededAuditAsync(f.S.Tenant, "record.correction_started"));
        Assert.Equal("examination_finished", await StatusOfAsync(f.S.Clerk, f.EncounterId)); // 受付の状態は変えない（6.1 の手順9）

        // 保存・確定
        revision = await SaveCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, "架空の理由：血圧の打ち間違い", "訂正した訴え：血圧 120/80");
        var finalize = await FinalizeAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, versionNumber: 2);
        Assert.Equal(HttpStatusCode.OK, finalize.StatusCode);
        var finalized = (await JsonOf(finalize))!;
        Assert.Equal(2, (int)finalized["versionNumber"]!);
        var v2 = (string)finalized["versionId"]!;
        Assert.NotEqual(f.VersionId, v2);

        // 古い版の行は全列そのまま（REQ-321 の1）
        Assert.Equal(before, await VersionRowAsync(f.VersionId));

        // 新しい版の行：置き換えた版、理由、確定した職員・時刻（REQ-321 の2・4）
        Assert.Equal(Guid.Parse(f.VersionId), (Guid)(await ScalarAdminAsync("SELECT supersedes_version_id FROM records.record_version WHERE id = @i", ("i", Guid.Parse(v2))))!);
        Assert.Equal(1, Convert.ToInt32(await ScalarAdminAsync("SELECT supersedes_version_number FROM records.record_version WHERE id = @i", ("i", Guid.Parse(v2))), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("架空の理由：血圧の打ち間違い", await ScalarAdminAsync("SELECT correction_reason FROM records.record_version WHERE id = @i", ("i", Guid.Parse(v2))));
        Assert.Equal(f.S.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT finalized_by FROM records.record_version WHERE id = @i", ("i", Guid.Parse(v2))))!);
        var v1At = (DateTime)(await ScalarAdminAsync("SELECT finalized_at FROM records.record_version WHERE id = @i", ("i", Guid.Parse(f.VersionId))))!;
        var v2At = (DateTime)(await ScalarAdminAsync("SELECT finalized_at FROM records.record_version WHERE id = @i", ("i", Guid.Parse(v2))))!;
        Assert.True(v2At >= v1At);

        // 受付ごとの一覧は最新の版だけ（7.2）。下書きは残らない
        var list = await ListRecordsOkAsync(f.S.Physician, f.EncounterId);
        var row = Assert.Single(list["finalizedVersions"]!.AsArray())!;
        Assert.Equal(v2, (string)row["versionId"]!);
        Assert.Equal(2, (int)row["versionNumber"]!);
        Assert.Equal("訂正した訴え：血圧 120/80", (string)row["subjective"]!);
        Assert.Empty(list["myDrafts"]!.AsArray());

        // 版の一覧：版2が最新、版1が訂正済みで、置き換えた版が分かる（7.3）
        var versions = (await VersionsOkAsync(f.S.Physician, f.RecordId))["versions"]!.AsArray();
        Assert.Equal([v2, f.VersionId], versions.Select(v => (string)v!["versionId"]!).ToArray());
        Assert.Equal("current", (string)versions[0]!["status"]!);
        Assert.Equal("superseded", (string)versions[1]!["status"]!);
        Assert.Equal(v2, (string)versions[1]!["supersededByVersionId"]!);
        Assert.Equal("架空の理由：血圧の打ち間違い", (string)versions[0]!["correctionReason"]!);
        Assert.Equal(2L, await CountSucceededAuditAsync(f.S.Tenant, "record.finalized")); // 版1と版2の確定で2行（訂正の確定も同じ符号。8節）
    }

    [Fact]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ321_1_a_second_correction_makes_version_3_that_supersedes_version_2()
    {
        var f = await OneFinalizedAsync();
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "架空の理由：一回目");
        var v2Row = await VersionRowAsync(v2);

        var (n, _) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, v2);
        Assert.Equal(3, n);
        // 下書きの元は版2（一つ前の版）
        Assert.Equal(v2, (string)(await ListRecordsOkAsync(f.S.Physician, f.EncounterId))["myDrafts"]![0]!["baseVersionId"]!);
        await DiscardOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, 3, 1, 1);
        var v3 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, v2, "架空の理由：二回目", attemptNumber: 2);

        Assert.Equal(Guid.Parse(v2), (Guid)(await ScalarAdminAsync("SELECT supersedes_version_id FROM records.record_version WHERE id = @i", ("i", Guid.Parse(v3))))!);
        Assert.Equal(v2Row, await VersionRowAsync(v2));
        Assert.Equal(3L, await CountAdminAsync("SELECT count(*) FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(f.RecordId))));
    }

    [Fact]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ321_1_a_correction_draft_after_a_correction_copies_the_latest_version_2_in_every_field_not_version_1()
    {
        // 版2で4欄と診療の日時を全部変えた後の訂正の下書きは、最新の版（版2）の写し。版1の写しだと、版2の訂正が気づかれずに戻る（6.1 の手順8）
        var f = await OneFinalizedAsync("版1の訴え");
        var at1 = await AcceptedAtInDbAsync(f.EncounterId);
        var at2 = at1.AddSeconds(-1);
        var v2 = await CorrectAllFieldsOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId,
            "架空の理由：全部直した", "版2の訴え", "版2の所見：120/80", "版2の評価", "版2の計画", at2);
        var v2Json = JsonNode.Parse(await VersionRowAsync(v2))!;
        var v1Json = JsonNode.Parse(await VersionRowAsync(f.VersionId))!;
        Assert.NotEqual((string)v1Json["objective"]!, (string)v2Json["objective"]!); // 前提：版1と版2は違う

        var (n, _) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, v2);
        Assert.Equal(3, n);

        var draft = Assert.Single((await ListRecordsOkAsync(f.S.Physician, f.EncounterId))["myDrafts"]!.AsArray())!;
        Assert.Equal("版2の訴え", (string)draft["subjective"]!);
        Assert.Equal("版2の所見：120/80", (string)draft["objective"]!);
        Assert.Equal("版2の評価", (string)draft["assessment"]!);
        Assert.Equal("版2の計画", (string)draft["plan"]!);
        Assert.Equal(v2Json["clinical_at"]!.GetValue<DateTimeOffset>(), draft["clinicalAt"]!.GetValue<DateTimeOffset>());
        Assert.NotEqual(v1Json["clinical_at"]!.GetValue<DateTimeOffset>(), draft["clinicalAt"]!.GetValue<DateTimeOffset>());
        Assert.NotEqual((string)v1Json["subjective"]!, (string)draft["subjective"]!);
    }

    // ---------- REQ-321 の3：理由が空・空白だけ・NULL では確定できない ----------

    [Theory]
    [Trait("Req", "REQ-321-3")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("　　")] // 全角の空白だけ（今の版の CHECK が通してしまう形。5.2 の注）
    [InlineData("\n\t\r")]
    [InlineData(" 　\n")]
    public async Task HZ103_REQ321_3_a_correction_with_an_empty_or_blank_reason_is_400_and_no_version_is_added(string reason)
    {
        var f = await OneFinalizedAsync();
        var (_, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        // 下書きでは空を許す（書きかけ。5.2）
        var save = await SaveAsync(f.S.Physician, f.RecordId, await CorrectionSaveBodyAsync(f.PatientId, f.EncounterId, revision, reason == "null" ? null : reason));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        revision = (int)(await JsonOf(save))!["revision"]!;

        var refused = await FinalizeAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, versionNumber: 2);
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, "correction-reason-required");
        Assert.Equal(1, await CountVersionsAsync(f.S.Tenant));
        Assert.Equal(1L, await CountSucceededAuditAsync(f.S.Tenant, "record.finalized")); // 版1の確定だけ
        Assert.Null(await ScalarAdminAsync("SELECT finalized_version_id FROM records.record_draft WHERE record_id = @r AND version_number = 2", ("r", Guid.Parse(f.RecordId))));
    }

    [Fact]
    [Trait("Req", "REQ-321-3")]
    public async Task REQ321_3_a_reason_over_500_characters_is_refused_and_exactly_500_is_finalized()
    {
        var f = await OneFinalizedAsync();
        var (_, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        var tooLong = await SaveAsync(f.S.Physician, f.RecordId, await CorrectionSaveBodyAsync(f.PatientId, f.EncounterId, revision, new string('理', 501)));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode); // 下書きの CHECK も 500 文字以下（5.2）
        revision = await SaveCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, new string('理', 500));

        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, versionNumber: 2)).StatusCode);
        Assert.Equal(2, await CountVersionsAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-321-3")]
    public async Task REQ321_3_a_correction_reason_sent_to_a_version_1_draft_is_400()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);

        var body = await CorrectionSaveBodyAsync(p.Id, e, revision, "版1に理由を送る", versionNumber: 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(s.Physician, recordId, body)).StatusCode); // 6.2：版1の下書きに送ったら 400
        Assert.Equal(revision, Convert.ToInt32(await ScalarAdminAsync("SELECT revision FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(recordId))), System.Globalization.CultureInfo.InvariantCulture));
    }

    // ---------- REQ-321 の5：書き手の医師だけ ----------

    [Fact]
    [Trait("Req", "REQ-321-5")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ321_5_another_physician_cannot_start_a_correction_and_nothing_is_written_but_the_denial()
    {
        var f = await OneFinalizedAsync();
        var (other, _) = await SecondPhysicianAsync(f.S);
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);
        var deniedBefore = await DenialsAsync(f.S.Tenant);

        var response = await StartCorrectionAsync(other, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "not-record-author");
        Assert.DoesNotContain("架空の訴え", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 中身を返さない
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
        Assert.Equal(0L, await CountSucceededAuditAsync(f.S.Tenant, "record.correction_started"));
        Assert.True(await DenialsAsync(f.S.Tenant) > deniedBefore, "拒否の記録が残っていない（8節）");
    }

    [Theory]
    [Trait("Req", "REQ-321-5")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task REQ321_5_staff_who_are_not_physicians_get_403_on_correction_and_nothing_is_written(Role role)
    {
        var f = await OneFinalizedAsync();
        var (browser, _) = await LoginStaffAsync(f.S.Tenant, "test-user-31", "架空 職員", role);
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        var response = await StartCorrectionAsync(browser, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-321-5")]
    [Trait("Req", "NFR-012-3")]
    [Trait("Hazard", "HZ-102")]
    public async Task HZ102_REQ321_5_another_physician_cannot_save_or_finalize_the_authors_correction_draft()
    {
        var f = await OneFinalizedAsync();
        var (_, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        revision = await SaveCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, "架空の理由");
        var (other, _) = await SecondPhysicianAsync(f.S);
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        var save = await SaveAsync(other, f.RecordId, await CorrectionSaveBodyAsync(f.PatientId, f.EncounterId, revision, "別の医師の理由", "別の医師が書いた"));
        var finalize = await FinalizeAsync(other, f.RecordId, f.PatientId, f.EncounterId, revision, versionNumber: 2);

        Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, finalize.StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-321-5")]
    public async Task REQ321_5_a_signed_out_request_is_401_and_writes_nothing()
    {
        var f = await OneFinalizedAsync();
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        var response = await StartCorrectionAsync(NewBrowser(), f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    // ---------- REQ-321 の6・REQ-326：同時の訂正 ----------

    [Fact]
    [Trait("Req", "REQ-321-6")]
    [Trait("Req", "REQ-326")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_REQ321_6_two_corrections_started_at_the_same_time_make_one_draft_and_the_other_is_409()
    {
        var f = await OneFinalizedAsync();
        var tab2 = f.S.Physician; // 同じ医師の2つのタブ（同じセッション）

        var results = await Task.WhenAll(
            StartCorrectionAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId),
            StartCorrectionAsync(tab2, f.RecordId, f.PatientId, f.EncounterId, f.VersionId));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(results, r => r.StatusCode != HttpStatusCode.Created);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "open-draft-exists");
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM records.record_draft WHERE record_id = @r AND version_number = 2", ("r", Guid.Parse(f.RecordId))));
    }

    [Fact]
    [Trait("Req", "REQ-321-6")]
    [Trait("Req", "REQ-326")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_REQ321_6_finalizing_the_same_correction_from_two_tabs_makes_one_version_and_nothing_is_overwritten()
    {
        var f = await OneFinalizedAsync();
        var (_, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        revision = await SaveCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, "架空の理由：タブ1", "タブ1の中身");

        // タブ1が確定した後、タブ2が古い revision のまま保存・確定しようとする
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, versionNumber: 2)).StatusCode);
        var v2 = (string)(await ScalarAdminAsync("SELECT id::text FROM records.record_version WHERE record_id = @r AND version_number = 2", ("r", Guid.Parse(f.RecordId))))!;
        var v2Row = await VersionRowAsync(v2);
        var save = await SaveAsync(f.S.Physician, f.RecordId, await CorrectionSaveBodyAsync(f.PatientId, f.EncounterId, revision, "架空の理由：タブ2", "タブ2の中身"));
        var finalize = await FinalizeAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, versionNumber: 2);

        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
        Assert.Contains(await ProblemTypeAsync(finalize), new[] { Problem("draft-already-finalized"), Problem("draft-revision-conflict"), Problem("request-id-reused") });
        Assert.Equal(2, await CountVersionsAsync(f.S.Tenant));
        Assert.Equal(v2Row, await VersionRowAsync(v2));
    }

    [Fact]
    [Trait("Req", "REQ-321-6")]
    [Trait("Req", "REQ-326")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ326_a_correction_based_on_a_version_that_is_no_longer_latest_is_409_version_not_latest()
    {
        var f = await OneFinalizedAsync();
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId); // 別のタブで訂正を済ませた
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        var response = await StartCorrectionAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId); // 古い画面は版1を見ている

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "version-not-latest");
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains(v2, raw, StringComparison.Ordinal); // 最新の版の ID を返す（6.1 の手順7）
        Assert.DoesNotContain("訂正した訴え", raw, StringComparison.Ordinal); // 中身は返さない
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    // ---------- 照合（6.0）：画面で開いた患者・受付と違えば 409 ----------

    [Theory]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-101")]
    [InlineData("other-patient")]
    [InlineData("other-encounter")]
    [InlineData("other-patient-and-encounter")]
    public async Task HZ101_NFR027_starting_a_correction_with_another_patient_or_encounter_in_the_body_is_409_and_nothing_is_written(string which)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2)); // 同じ読みの P1'
        var (e1, r1, v1) = await FinalizedRecordOnNewEncounterAsync(s, p1.Id, "P1の記録");
        var (e1b, _, _) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1'の記録");
        var (patient, encounter) = which switch
        {
            "other-patient" => (p1b.Id, e1),
            "other-encounter" => (p1.Id, e1b),
            _ => (p1b.Id, e1b),
        };
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        var response = await StartCorrectionAsync(s.Physician, r1, patient, encounter, v1);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-101")]
    [InlineData("save")]
    [InlineData("finalize")]
    public async Task HZ101_NFR027_saving_or_finalizing_a_correction_draft_from_another_patients_screen_is_409_and_nothing_is_written(string operation)
    {
        // 2つのタブで P1 と P1' を開き、P1' の記録の訂正の下書きに、P1 の画面から書く（11節の「訂正の下書きを別の患者の画面で書く」）
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e1, _, _) = await FinalizedRecordOnNewEncounterAsync(s, p1.Id, "P1の記録");
        var (e1b, r1b, v1b) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1'の記録");
        var (_, revision) = await StartCorrectionOkAsync(s.Physician, r1b, p1b.Id, e1b, v1b);
        revision = await SaveCorrectionOkAsync(s.Physician, r1b, p1b.Id, e1b, revision, "架空の理由", "P1'の訂正");
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        var response = operation == "save"
            ? await SaveAsync(s.Physician, r1b, await CorrectionSaveBodyAsync(p1.Id, e1, revision, "P1の画面の理由", "P1の所見"))
            : await FinalizeAsync(s.Physician, r1b, p1.Id, e1, revision, versionNumber: 2);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    // ---------- 失敗の場合：存在しない・別の医療機関、取消した記録、確定していない記録、不正な入力 ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task REQ703_a_correction_of_a_record_of_another_tenant_is_404_with_the_same_body_as_an_unknown_id()
    {
        var a = await OneFinalizedAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var before = await RecordTablesFingerprintAsync(a.S.Tenant);

        var foreign = await StartCorrectionAsync(b.Physician, a.RecordId, a.PatientId, a.EncounterId, a.VersionId);
        var unknown = await StartCorrectionAsync(b.Physician, Guid.NewGuid().ToString(), a.PatientId, a.EncounterId, a.VersionId);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.True(Zero.Api.Tests.TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(before, await RecordTablesFingerprintAsync(a.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-321-1")]
    public async Task REQ321_1_a_record_whose_version_1_is_not_finalized_cannot_be_corrected()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, _) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        var response = await StartCorrectionAsync(s.Physician, recordId, p.Id, e, Guid.NewGuid().ToString());

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "open-draft-exists"); // 版1が確定していない（6.1 の手順6）
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-321-1")]
    [InlineData("missing-request-id")]
    [InlineData("missing-base-version")]
    [InlineData("base-version-not-a-guid")]
    [InlineData("unknown-field")]
    public async Task REQ321_1_invalid_correction_input_is_400_and_nothing_is_written(string defect)
    {
        var f = await OneFinalizedAsync();
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = f.PatientId,
            ["encounterId"] = f.EncounterId,
            ["baseVersionId"] = f.VersionId,
        };
        switch (defect)
        {
            case "missing-request-id": body.Remove("requestId"); break;
            case "missing-base-version": body.Remove("baseVersionId"); break;
            case "base-version-not-a-guid": body["baseVersionId"] = "版1"; break;
            default: body["subjective"] = "作成の本文に中身を入れる"; break; // 本文の知らない項目は 400（7節）
        }

        var before = await RecordTablesFingerprintAsync(f.S.Tenant);
        var response = await f.S.Physician.PostAsync($"{Rec}/{f.RecordId}/corrections", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-321-1")]
    public async Task REQ321_1_a_base_version_of_another_record_is_409_version_not_latest_and_nothing_is_written()
    {
        var f = await OneFinalizedAsync();
        var (_, _, otherVersion) = await FinalizedRecordOnNewEncounterAsync(f.S, f.PatientId, "同じ患者の別の記録", f.S.Diabetes);
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        var response = await StartCorrectionAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, otherVersion);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "version-not-latest");
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    // ---------- 二重に送った・途中で止まった（ADR-0012） ----------

    [Fact]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_REQ321_1_sending_the_same_correction_request_twice_returns_the_same_draft_and_a_reused_request_id_is_409()
    {
        var f = await OneFinalizedAsync();
        var requestId = Guid.NewGuid();

        var first = await StartCorrectionAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, requestId);
        var again = await StartCorrectionAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, requestId);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"送り直しが {(int)again.StatusCode}"); // 6.1 の手順3：200 で同じ下書き
        Assert.Equal((int)(await JsonOf(first))!["versionNumber"]!, (int)(await JsonOf(again))!["versionNumber"]!);
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM records.record_draft WHERE record_id = @r AND version_number = 2", ("r", Guid.Parse(f.RecordId))));
        Assert.Equal(1L, await CountSucceededAuditAsync(f.S.Tenant, "record.correction_started"));

        // 同じ requestId を別の記録に使い回す：409 request-id-reused
        var (e2, r2, v2) = await FinalizedRecordOnNewEncounterAsync(f.S, f.PatientId, "別の記録", f.S.Diabetes);
        var reused = await StartCorrectionAsync(f.S.Physician, r2, f.PatientId, e2, v2, requestId);
        await AssertProblemAsync(reused, HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM records.record_draft WHERE record_id = @r AND version_number = 2", ("r", Guid.Parse(r2))));
    }

    [Fact]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_REQ321_stopped_midway_when_the_audit_cannot_be_written_no_correction_draft_is_left()
    {
        var f = await OneFinalizedAsync();
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);
        await using (var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var revoke = new Npgsql.NpgsqlCommand("REVOKE INSERT ON audit.audit_entry FROM zero_app", admin);
            await revoke.ExecuteNonQueryAsync(Ct);
        }

        HttpResponseMessage response;
        try
        {
            response = await StartCorrectionAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        }
        finally
        {
            await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
            await admin.OpenAsync(Ct);
            await using var grant = new Npgsql.NpgsqlCommand("GRANT INSERT ON audit.audit_entry TO zero_app", admin);
            await grant.ExecuteNonQueryAsync(Ct);
        }

        Assert.True((int)response.StatusCode >= 500);
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant)); // 監査が書けなければ下書きも残らない（1つの作業の単位）
    }

    // ---------- 破棄の後のやり直し（試み2。3.3） ----------

    [Fact]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ321_after_discarding_a_correction_draft_the_correction_can_be_started_again_as_attempt_2()
    {
        var f = await OneFinalizedAsync();
        var (n, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        revision = await SaveCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, revision, "やめた理由", "やめた訂正");
        await DiscardOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, n, 1, revision, "架空の理由：訂正をやめた");

        // 破棄の後、版2の訂正をもう一度始められる（試み2）。中身は版1の写しから始まる
        var (n2, _) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        Assert.Equal(2, n2);
        Assert.Equal(2, Convert.ToInt32(await ScalarAdminAsync(
            "SELECT max(attempt_number) FROM records.record_draft WHERE record_id = @r AND version_number = 2", ("r", Guid.Parse(f.RecordId))), System.Globalization.CultureInfo.InvariantCulture));
        var draft = Assert.Single((await ListRecordsOkAsync(f.S.Physician, f.EncounterId))["myDrafts"]!.AsArray())!; // 破棄した下書きは出さない（7.2）
        Assert.Equal("架空の訴え", (string)draft["subjective"]!);

        // 破棄した試み1の行は消えず、中身も変わらない
        Assert.Equal("やめた訂正", await ScalarAdminAsync(
            "SELECT subjective FROM records.record_draft WHERE record_id = @r AND version_number = 2 AND attempt_number = 1", ("r", Guid.Parse(f.RecordId))));
    }
}
