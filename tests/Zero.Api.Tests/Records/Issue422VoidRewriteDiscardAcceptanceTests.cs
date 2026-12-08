using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 記録の取消・書き直し・下書きの破棄（#422、リスクA。REQ-323 の1〜4・6、HZ-105・HZ-108）の受入試験。実装より先に qa が書いた。
/// 設計メモ docs/specs/record-corrections.md の 3.4・6.3〜6.5・7.1・7.2・8・9節・12.1。
/// P1・P1' は同じ読みの架空の2人（Person(1)・Person(2)：カナが同じで生年月日が違う）。HZ-108 の筋書き：P1 の診察を P1' の受付に書いて確定してしまった。
/// 推測した点は <see cref="Issue422TestBase"/> の冒頭。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue422VoidRewriteDiscardAcceptanceTests : Issue422TestBase
{
    /// <summary>P1・P1' と、P1' の受付に誤って確定した記録（P1 の診察の内容）、同じ日の P1 の受付まで。</summary>
    private sealed record Mixup(Setup S, string P1, string P1b, string P1Encounter, string P1bEncounter, string WrongRecord, string WrongVersion);

    private async Task<Mixup> MixupAsync()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e1b, wrong, wrongVersion) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1の診察：架空の訴え");
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        return new Mixup(s, p1.Id, p1b.Id, e1, e1b, wrong, wrongVersion);
    }

    // ---------- 取消（REQ-323 の1・3） ----------

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Req", "REQ-323-3")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ108_REQ323_1_3_voiding_with_a_reason_adds_a_voiding_row_keeps_the_version_and_does_not_change_the_encounter()
    {
        var m = await MixupAsync();
        var versionBefore = await VersionRowAsync(m.WrongVersion);

        var response = await VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "架空の理由：P1 の診察を P1' に書いた");
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, raw);
        var result = JsonNode.Parse(raw)!;

        Assert.Equal(m.WrongRecord, (string)result["recordId"]!);
        Assert.NotNull(result["voidedAt"]);
        Assert.Equal("examination_finished", (string)result["encounterStatus"]!); // 受付の状態は変えない（3.1）
        Assert.True(result["encounterRecordsAllVoided"]!.GetValue<bool>());
        Assert.DoesNotContain("P1の診察", raw, StringComparison.Ordinal); // 書き込みの応答は中身を返さない（7節）

        Assert.Equal(versionBefore, await VersionRowAsync(m.WrongVersion)); // 版の中身は変わらない（REQ-323 の3）
        Assert.Equal(1L, await CountVoidingsAsync(m.S.Tenant));
        Assert.Equal("架空の理由：P1 の診察を P1' に書いた", await ScalarAdminAsync("SELECT reason FROM records.record_voiding WHERE record_id = @r", ("r", Guid.Parse(m.WrongRecord))));
        Assert.Equal(m.S.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT voided_by FROM records.record_voiding WHERE record_id = @r", ("r", Guid.Parse(m.WrongRecord))))!);
        Assert.Equal(Guid.Parse(m.WrongVersion), (Guid)(await ScalarAdminAsync("SELECT voided_version_id FROM records.record_voiding WHERE record_id = @r", ("r", Guid.Parse(m.WrongRecord))))!);
        Assert.Equal("examination_finished", await StatusOfAsync(m.S.Clerk, m.P1bEncounter));
        Assert.Equal(1L, await CountSucceededAuditAsync(m.S.Tenant, "record.voided"));
        Assert.Equal(1L, await CountAuditAsync(m.S.Tenant, "record.voided", m.P1b));
        Assert.False(await AuditRowsContainAsync(m.S.Tenant, "P1 の診察を P1' に書いた")); // 理由は監査に入れない（8節）
    }

    [Fact]
    [Trait("Req", "REQ-323-2")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_2_the_encounter_record_list_still_shows_the_voided_record_with_the_voiding_and_without_the_rewrite_target()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "架空の理由：取り違え");
        await RewriteOkAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord);

        // 受付ごとの一覧は取消した記録も出し、取消の印・理由を付ける（7.2）。書き直した先（P1）は出さない
        var list = await ListRecordsOkAsync(m.S.Physician, m.P1bEncounter);
        var row = Assert.Single(list["finalizedVersions"]!.AsArray())!;
        Assert.Equal(m.WrongRecord, (string)row["recordId"]!);
        Assert.Equal("架空の理由：取り違え", (string)row["voiding"]!["reason"]!);
        Assert.NotNull(row["voiding"]!["voidedAt"]);
        Assert.Null(row["rewriteOf"]);
        var raw = await ListRecordsRawAsync(m.S.Physician, m.P1bEncounter);
        Assert.DoesNotContain(m.P1, raw, StringComparison.Ordinal); // P1' の受付の画面に P1 の識別情報を出さない
        Assert.DoesNotContain(m.P1Encounter, raw, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "REQ-323-1")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("　")]
    [InlineData("\n")]
    [InlineData("over-500")]
    public async Task REQ323_1_voiding_with_an_empty_blank_or_too_long_reason_is_400_and_nothing_is_written(string reason)
    {
        var m = await MixupAsync();
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        var response = await VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion,
            reason switch { "null" => null, "over-500" => new string('理', 501), _ => reason });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(await ProblemTypeAsync(response), new[] { Problem("void-reason-required"), Problem("void-reason-too-long") });
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
        Assert.Equal(0L, await CountSucceededAuditAsync(m.S.Tenant, "record.voided"));
    }

    // ---------- 取消は書き手の医師だけ（REQ-323 の6） ----------

    [Fact]
    [Trait("Req", "REQ-323-6")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_6_another_physician_cannot_void_and_nothing_is_written_but_the_denial()
    {
        var m = await MixupAsync();
        var (other, _) = await SecondPhysicianAsync(m.S);
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);
        var deniedBefore = await DenialsAsync(m.S.Tenant);

        var response = await VoidAsync(other, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "別の医師の取消");

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "not-record-author");
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
        Assert.True(await DenialsAsync(m.S.Tenant) > deniedBefore);
    }

    [Theory]
    [Trait("Req", "REQ-323-6")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task REQ323_6_staff_who_are_not_physicians_get_403_on_void_discard_and_rewrite_sources(Role role)
    {
        var m = await MixupAsync();
        var (browser, _) = await LoginStaffAsync(m.S.Tenant, "test-user-31", "架空 職員", role);
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await VoidAsync(browser, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "理由")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DiscardAsync(browser, m.WrongRecord, m.P1b, m.P1bEncounter, 1, 1, 1, "理由")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RewriteSourcesAsync(browser, m.P1Encounter)).StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-6")]
    public async Task REQ323_6_signed_out_requests_to_void_discard_rewrite_and_candidates_are_401()
    {
        var m = await MixupAsync();
        var anonymous = NewBrowser();
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        Assert.Equal(HttpStatusCode.Unauthorized, (await VoidAsync(anonymous, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "理由")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DiscardAsync(anonymous, m.WrongRecord, m.P1b, m.P1bEncounter, 1, 1, 1, "理由")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RewriteAsync(anonymous, m.P1Encounter, m.P1, m.WrongRecord)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RewriteSourcesAsync(anonymous, m.P1Encounter)).StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    // ---------- 取消の失敗の場合 ----------

    [Theory]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-101")]
    [InlineData("other-patient")]
    [InlineData("other-encounter")]
    public async Task HZ101_NFR027_voiding_from_another_patients_screen_is_409_and_nothing_is_written(string which)
    {
        var m = await MixupAsync();
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        var response = which == "other-patient"
            ? await VoidAsync(m.S.Physician, m.WrongRecord, m.P1, m.P1bEncounter, m.WrongVersion, "理由")
            : await VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1Encounter, m.WrongVersion, "理由");

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_REQ323_1_sending_the_same_void_twice_returns_the_same_result_and_another_void_is_409_already_voided()
    {
        var m = await MixupAsync();
        var requestId = Guid.NewGuid();

        var first = await VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "架空の理由", requestId);
        var again = await VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "架空の理由", requestId);
        var another = await VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "別の理由");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((string)(await JsonOf(first))!["voidedAt"]!, (string)(await JsonOf(again))!["voidedAt"]!);
        await AssertProblemAsync(another, HttpStatusCode.Conflict, "record-already-voided");
        Assert.Equal(1L, await CountVoidingsAsync(m.S.Tenant));
        Assert.Equal("架空の理由", await ScalarAdminAsync("SELECT reason FROM records.record_voiding WHERE record_id = @r", ("r", Guid.Parse(m.WrongRecord))));
        Assert.Equal(1L, await CountSucceededAuditAsync(m.S.Tenant, "record.voided"));
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_REQ323_1_voids_sent_at_the_same_time_make_one_voiding()
    {
        var m = await MixupAsync();

        var results = await Task.WhenAll(
            VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "タブ1"),
            VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "タブ2"));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        await AssertProblemAsync(Assert.Single(results, r => r.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, "record-already-voided");
        Assert.Equal(1L, await CountVoidingsAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ323_a_voided_record_cannot_be_corrected_or_voided_again_and_its_correction_draft_cannot_be_finalized()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        await AssertProblemAsync(await StartCorrectionAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion), HttpStatusCode.Conflict, "record-voided");
        await AssertProblemAsync(await FinalizeAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, 1), HttpStatusCode.Conflict, "record-voided");
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ323_a_record_with_an_open_correction_draft_cannot_be_voided_until_the_draft_is_discarded()
    {
        var m = await MixupAsync();
        var (n, revision) = await StartCorrectionOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        await AssertProblemAsync(await VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "理由"), HttpStatusCode.Conflict, "open-draft-exists");
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));

        await DiscardOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, n, 1, revision);
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ323_voiding_an_old_version_after_a_correction_is_409_version_not_latest()
    {
        var m = await MixupAsync();
        var v2 = await CorrectOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        var response = await VoidAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "古い画面からの取消");

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "version-not-latest");
        Assert.Contains(v2, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));

        // 最新の版を指せば取消せ、取消の行は最新の版（版2）を指す
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, v2);
        Assert.Equal(2, Convert.ToInt32(await ScalarAdminAsync("SELECT voided_version_number FROM records.record_voiding WHERE record_id = @r", ("r", Guid.Parse(m.WrongRecord))), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Req", "REQ-323-1")]
    public async Task REQ323_a_record_that_is_not_finalized_cannot_be_voided_and_must_be_discarded()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, _) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        await AssertProblemAsync(await VoidAsync(s.Physician, recordId, p.Id, e, Guid.NewGuid().ToString(), "理由"), HttpStatusCode.Conflict, "record-not-finalized");
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task REQ703_void_discard_and_rewrite_with_ids_of_another_tenant_are_404_like_unknown_ids()
    {
        var a = await MixupAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pb = await RegisterOkAsync(b.Clerk, Person(1));
        var eb = await CreateOkAsync(b.Clerk, CreateBody(pb.Id, b));
        await VoidOkAsync(a.S.Physician, a.WrongRecord, a.P1b, a.P1bEncounter, a.WrongVersion);
        var before = await RecordTablesFingerprintAsync(a.S.Tenant);

        var foreignVoid = await VoidAsync(b.Physician, a.WrongRecord, a.P1b, a.P1bEncounter, a.WrongVersion, "理由");
        var unknownVoid = await VoidAsync(b.Physician, Guid.NewGuid().ToString(), a.P1b, a.P1bEncounter, a.WrongVersion, "理由");
        Assert.Equal(HttpStatusCode.NotFound, foreignVoid.StatusCode);
        Assert.True(Zero.Api.Tests.TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await foreignVoid.Content.ReadAsStringAsync(Ct), await unknownVoid.Content.ReadAsStringAsync(Ct)));

        Assert.Equal(HttpStatusCode.NotFound, (await DiscardAsync(b.Physician, a.WrongRecord, a.P1b, a.P1bEncounter, 1, 1, 1, "理由")).StatusCode);

        // B の医師が、B の受付に A の取消した記録を写す：写す元は存在しないのと同じ（6.4 の手順4）
        var foreignRewrite = await RewriteAsync(b.Physician, eb, pb.Id, a.WrongRecord);
        Assert.Equal(HttpStatusCode.NotFound, foreignRewrite.StatusCode);
        Assert.DoesNotContain("P1の診察", await foreignRewrite.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0L, await CountRecordsAsync(b.Tenant));
        Assert.Empty(await RewriteSourceIdsAsync(b.Physician, eb));
        Assert.Equal(before, await RecordTablesFingerprintAsync(a.S.Tenant));
    }

    // ---------- 書き直し（REQ-323 の4） ----------

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_voiding_does_not_rewrite_automatically_and_the_rewrite_copies_the_voided_version_into_a_new_unfinalized_draft_of_p1()
    {
        var m = await MixupAsync();
        var voidedVersion = await VoidVersionContentAsync(m.WrongVersion);
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);

        // 取消だけでは P1 に何もできない（自動では書き直さない）
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM records.clinical_record WHERE patient_id = @p", ("p", Guid.Parse(m.P1))));
        Assert.Equal("accepted", await StatusOfAsync(m.S.Clerk, m.P1Encounter));

        // 候補に出る：写す元の患者（P1'）の識別情報と取消の理由・日時だけで、中身は返さない（6.4）
        var candidates = await RewriteSourcesAsync(m.S.Physician, m.P1Encounter);
        Assert.Equal(HttpStatusCode.OK, candidates.StatusCode);
        var candidatesRaw = await candidates.Content.ReadAsStringAsync(Ct);
        var item = Assert.Single(JsonNode.Parse(candidatesRaw)!["items"]!.AsArray())!;
        Assert.Equal(m.WrongRecord, (string)item["recordId"]!);
        Assert.Equal(new DateOnly(1980, 4, 3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (string)item["patient"]!["birthDate"]!); // Person(2) の生年月日
        Assert.DoesNotContain("P1の診察", candidatesRaw, StringComparison.Ordinal);
        Assert.DoesNotContain("架空の所見", candidatesRaw, StringComparison.Ordinal);

        // 書き直し：P1 の受付に、取消した版の写しの下書き。確定はしない
        var (newRecord, _) = await RewriteOkAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord);
        Assert.Equal(1, await CountVersionsAsync(m.S.Tenant)); // 版は P1' の1つだけ（自動では確定しない）
        var draft = Assert.Single((await ListRecordsOkAsync(m.S.Physician, m.P1Encounter))["myDrafts"]!.AsArray())!;
        Assert.Equal(newRecord, (string)draft["recordId"]!);
        Assert.Equal(m.WrongRecord, (string)draft["rewriteOf"]!["recordId"]!); // 7.2：写した元（recordId・voidedAt）
        Assert.NotNull(draft["rewriteOf"]!["voidedAt"]);
        Assert.Equal(voidedVersion.S, (string)draft["subjective"]!);
        Assert.Equal(voidedVersion.O, (string)draft["objective"]!);
        Assert.Equal(voidedVersion.A, (string)draft["assessment"]!);
        Assert.Equal(voidedVersion.P, (string)draft["plan"]!);
        Assert.Equal(voidedVersion.ClinicalAt, draft["clinicalAt"]!.GetValue<DateTimeOffset>()); // 診療の日時を引き継ぐ（3.4.1）

        // 写した元が記録に残る（新しい記録の行）
        Assert.Equal(Guid.Parse(m.WrongRecord), (Guid)(await ScalarAdminAsync("SELECT rewrite_of_record_id FROM records.clinical_record WHERE id = @i", ("i", Guid.Parse(newRecord))))!);
        Assert.Equal(Guid.Parse(m.P1b), (Guid)(await ScalarAdminAsync("SELECT rewrite_of_patient_id FROM records.clinical_record WHERE id = @i", ("i", Guid.Parse(newRecord))))!);
        Assert.Equal(Guid.Parse(m.P1), (Guid)(await ScalarAdminAsync("SELECT patient_id FROM records.clinical_record WHERE id = @i", ("i", Guid.Parse(newRecord))))!);

        // 監査：P1 の側に作成、P1' の側に写されたこと（8節）
        Assert.Equal(1L, await CountAuditAsync(m.S.Tenant, "record.draft_created", m.P1));
        Assert.Equal(1L, await CountAuditAsync(m.S.Tenant, "record.rewrite_source_copied", m.P1b));

        // 医師が確かめて確定すると、P1 の記録になり、P1 の受付が診察終了になる
        var revision = (int)draft["revision"]!;
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(m.S.Physician, newRecord, m.P1, m.P1Encounter, revision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(m.S.Clerk, m.P1Encounter));
        var p1Row = Assert.Single((await ListRecordsOkAsync(m.S.Physician, m.P1Encounter))["finalizedVersions"]!.AsArray())!;
        Assert.Equal(m.WrongRecord, (string)p1Row["rewriteOf"]!["recordId"]!);

        // P1' の版は変わらない
        Assert.Equal(voidedVersion.Row, await VersionRowAsync(m.WrongVersion));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ108_REQ323_4_a_record_corrected_before_voiding_is_rewritten_from_the_voided_latest_version_not_version_1()
    {
        // P1' の記録を一度訂正（版2）した後、取消して P1 に書き直す。写すのは取消したときの版（版2）。版1を写すと、訂正の前の誤りが P1 の下書きに入る（6.4 の手順6）
        var m = await MixupAsync();
        var at2 = (await AcceptedAtInDbAsync(m.P1bEncounter)).AddSeconds(1);
        var v2 = await CorrectAllFieldsOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion,
            "架空の理由：数値の誤記", "版2の訴え", "版2の所見：120/80", "版2の評価", "版2の計画", at2);
        var v1 = await VoidVersionContentAsync(m.WrongVersion);
        var v2Content = await VoidVersionContentAsync(v2);
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, v2);

        var (newRecord, _) = await RewriteOkAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord);

        var draft = Assert.Single((await ListRecordsOkAsync(m.S.Physician, m.P1Encounter))["myDrafts"]!.AsArray())!;
        Assert.Equal(newRecord, (string)draft["recordId"]!);
        Assert.Equal(v2Content.S, (string)draft["subjective"]!);
        Assert.Equal(v2Content.O, (string)draft["objective"]!);
        Assert.Equal(v2Content.A, (string)draft["assessment"]!);
        Assert.Equal(v2Content.P, (string)draft["plan"]!);
        Assert.Equal(v2Content.ClinicalAt, draft["clinicalAt"]!.GetValue<DateTimeOffset>());
        // 版1の値ではない
        Assert.NotEqual(v1.S, (string)draft["subjective"]!);
        Assert.NotEqual(v1.O, (string)draft["objective"]!);
        Assert.NotEqual(v1.ClinicalAt, draft["clinicalAt"]!.GetValue<DateTimeOffset>());
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-010")]
    public async Task HZ108_HZ010_each_rewrite_candidate_row_shows_the_patient_number_name_and_birth_date_of_that_records_own_patient()
    {
        // 候補が複数あるとき、行の記録の ID と別の患者の番号・氏名・生年月日が組み合わさって出ると、別人の記録を写してしまう。氏名・生年月日が違う3人で、行ごとに突き合わせる
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var people = new List<(Registered Patient, string Name, string BirthDate, string Record)>();
        foreach (var (i, name) in new[] { (2, "試験　次郎"), (3, "検証　花子"), (4, "仮想　三郎") })
        {
            var body = Person(i);
            body["name"] = name;
            var patient = await RegisterOkAsync(s.Clerk, body);
            var (e, r, v) = await FinalizedRecordOnNewEncounterAsync(s, patient.Id, $"記録{i}");
            await VoidOkAsync(s.Physician, r, patient.Id, e, v);
            people.Add((patient, name, (string)body["birthDate"]!, r));
        }
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));

        var response = await RewriteSourcesAsync(s.Physician, e1);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var envelope = (await JsonOf(response))!;
        Assert.Equal(e1, (string)envelope["encounterId"]!);
        Assert.Equal(p1.Id, (string)envelope["patientId"]!);
        var items = envelope["items"]!.AsArray();
        Assert.Equal(people.Count, items.Count);
        foreach (var person in people)
        {
            var row = Assert.Single(items, x => (string)x!["recordId"]! == person.Record)!;
            Assert.Equal(person.Patient.Number, (string)row["patient"]!["patientNumber"]!);
            Assert.Equal(person.Name, (string)row["patient"]!["name"]!);
            Assert.Equal(person.BirthDate, (string)row["patient"]!["birthDate"]!);
            Assert.Null(row["patient"]!["patientId"]); // 内部の患者 ID は返さない（7.1）
            // ほかの候補の患者の値を含まない
            var rowText = row.ToJsonString();
            foreach (var other in people.Where(o => o.Record != person.Record))
            {
                Assert.DoesNotContain(other.Name, rowText, StringComparison.Ordinal);
                Assert.NotEqual(other.BirthDate, (string)row["patient"]!["birthDate"]!);
            }
        }
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_a_rewrite_draft_whose_clinical_at_was_moved_to_another_day_is_refused_at_finalize_and_adds_no_version()
    {
        // 書き直しの下書きの診療の日時を別の日に打ち直した場合の2つ目の守り（3.4.1。確定の条件 clinical-at-outside-service-date）
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var (newRecord, revision) = await RewriteOkAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord);
        var otherDay = (await AcceptedAtInDbAsync(m.P1Encounter)).AddDays(3);

        var save = await SaveAsync(m.S.Physician, newRecord, SaveBody(m.P1, m.P1Encounter, revision, "書き直し", "所見", "評価", "計画", otherDay));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        revision = (int)(await JsonOf(save))!["revision"]!;

        var refused = await FinalizeAsync(m.S.Physician, newRecord, m.P1, m.P1Encounter, revision);
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, "clinical-at-outside-service-date");
        Assert.Equal(1, await CountVersionsAsync(m.S.Tenant)); // P1' の版1だけ
        Assert.Equal("accepted", await StatusOfAsync(m.S.Clerk, m.P1Encounter));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_rewriting_into_an_encounter_of_the_same_patient_is_409_and_not_a_candidate()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var otherEncounterOfP1b = await CreateOkAsync(m.S.Clerk, CreateBody(m.P1b, m.S, m.S.Diabetes, sameDayReason: "架空の理由：同じ日の別の科"));
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        await AssertProblemAsync(await RewriteAsync(m.S.Physician, m.P1bEncounter, m.P1b, m.WrongRecord), HttpStatusCode.Conflict, "rewrite-same-patient"); // 同じ受付
        await AssertProblemAsync(await RewriteAsync(m.S.Physician, otherEncounterOfP1b, m.P1b, m.WrongRecord), HttpStatusCode.Conflict, "rewrite-same-patient"); // 同じ患者の別の受付
        Assert.Empty(await RewriteSourceIdsAsync(m.S.Physician, otherEncounterOfP1b));
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_a_record_that_is_not_voided_cannot_be_a_rewrite_source_and_is_not_a_candidate()
    {
        var m = await MixupAsync();
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        await AssertProblemAsync(await RewriteAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord), HttpStatusCode.Conflict, "rewrite-source-not-voided");
        Assert.Empty(await RewriteSourceIdsAsync(m.S.Physician, m.P1Encounter));
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Req", "REQ-323-6")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_another_physician_cannot_rewrite_a_record_voided_by_the_author_and_does_not_see_it_as_a_candidate()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var (other, otherStaff) = await SecondPhysicianAsync(m.S);
        var e1Other = await CreateOkAsync(m.S.Clerk, CreateBody(m.P1, m.S, m.S.Diabetes, sameDayReason: "架空の理由：同じ日の別の科", physician: otherStaff.StaffId));
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        await AssertProblemAsync(await RewriteAsync(other, e1Other, m.P1, m.WrongRecord), HttpStatusCode.Forbidden, "not-record-author");
        Assert.Empty(await RewriteSourceIdsAsync(other, e1Other));
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-101")]
    public async Task HZ101_REQ323_4_rewriting_with_a_patient_that_does_not_own_the_encounter_is_409_context_mismatch()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var p3 = await RegisterOkAsync(m.S.Clerk, Person(3));
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        await AssertProblemAsync(await RewriteAsync(m.S.Physician, m.P1Encounter, p3.Id, m.WrongRecord), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_rewriting_into_an_encounter_of_another_service_date_is_409_and_not_a_candidate()
    {
        // 3.4.1：写す先は写す元と同じ診療日の受付だけ。写す元の受付の診療日を、管理用の接続で前の日にする（別の日に気づいた場面）
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        await ScalarAdminAsync("WITH u AS (UPDATE reception.encounter SET service_date = service_date - 1 WHERE id = @i RETURNING 1) SELECT count(*) FROM u", ("i", Guid.Parse(m.P1bEncounter)));
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        var response = await RewriteAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "rewrite-service-date-mismatch");
        Assert.DoesNotContain(m.P1b, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 写す元の受付の診療日だけを返す
        Assert.Empty(await RewriteSourceIdsAsync(m.S.Physician, m.P1Encounter));
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_a_rewrite_into_a_cancelled_encounter_is_409_and_writes_nothing()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(m.S.Clerk, m.P1Encounter, m.P1, "架空の理由")).StatusCode);
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        Assert.Equal(HttpStatusCode.Conflict, (await RewriteAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord)).StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    // ---------- 1つの取消から生きている書き直しは1つ（3.4.2、11節の「1つの取消を重ねて写す」） ----------

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_a_voiding_already_rewritten_cannot_be_copied_again_to_p1_or_p3_and_leaves_the_candidates()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var (rewritten, revision) = await RewriteOkAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(m.S.Physician, rewritten, m.P1, m.P1Encounter, revision)).StatusCode);
        var p1Second = await CreateOkAsync(m.S.Clerk, CreateBody(m.P1, m.S, m.S.Diabetes, sameDayReason: "架空の理由：同じ日の別の科"));
        var p3 = await RegisterOkAsync(m.S.Clerk, Person(3));
        var p3Encounter = await CreateOkAsync(m.S.Clerk, CreateBody(p3.Id, m.S));
        var before = await RecordTablesFingerprintAsync(m.S.Tenant);

        var again = await RewriteAsync(m.S.Physician, p1Second, m.P1, m.WrongRecord);
        var third = await RewriteAsync(m.S.Physician, p3Encounter, p3.Id, m.WrongRecord);

        await AssertProblemAsync(again, HttpStatusCode.Conflict, "rewrite-source-already-rewritten");
        await AssertProblemAsync(third, HttpStatusCode.Conflict, "rewrite-source-already-rewritten");
        var raw = await third.Content.ReadAsStringAsync(Ct);
        Assert.Contains(rewritten, raw, StringComparison.Ordinal); // その書き直しの recordId だけを返す
        Assert.DoesNotContain(m.P1, raw, StringComparison.Ordinal); // 書き直した先の患者は返さない
        Assert.DoesNotContain("P1の診察", raw, StringComparison.Ordinal);
        Assert.Empty(await RewriteSourceIdsAsync(m.S.Physician, p1Second));
        Assert.Empty(await RewriteSourceIdsAsync(m.S.Physician, p3Encounter));
        Assert.Equal(before, await RecordTablesFingerprintAsync(m.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_after_discarding_the_rewritten_draft_or_voiding_the_rewritten_record_the_voiding_can_be_copied_again()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var p3 = await RegisterOkAsync(m.S.Clerk, Person(3));
        var p3Encounter = await CreateOkAsync(m.S.Clerk, CreateBody(p3.Id, m.S));

        // 誤って P3 に写した下書きを破棄すると、候補に戻り、P1 へ写し直せる
        var (toP3, p3Revision) = await RewriteOkAsync(m.S.Physician, p3Encounter, p3.Id, m.WrongRecord);
        Assert.Empty(await RewriteSourceIdsAsync(m.S.Physician, m.P1Encounter));
        await DiscardOkAsync(m.S.Physician, toP3, p3.Id, p3Encounter, 1, 1, p3Revision, "架空の理由：写す先を誤った");
        Assert.Equal([m.WrongRecord], await RewriteSourceIdsAsync(m.S.Physician, m.P1Encounter));

        // 次は確定した後に誤りに気づいた形：P3 に写して確定した記録を取消すと、候補に戻る
        var (toP3Again, revision2) = await RewriteOkAsync(m.S.Physician, p3Encounter, p3.Id, m.WrongRecord);
        var fin = await FinalizeAsync(m.S.Physician, toP3Again, p3.Id, p3Encounter, revision2);
        Assert.Equal(HttpStatusCode.OK, fin.StatusCode);
        await VoidOkAsync(m.S.Physician, toP3Again, p3.Id, p3Encounter, (string)(await JsonOf(fin))!["versionId"]!, "架空の理由：P3 へ写したのは誤り");
        Assert.Equal([m.WrongRecord], await RewriteSourceIdsAsync(m.S.Physician, m.P1Encounter)); // 書き直しの記録の取消は候補に出ない（元の取消だけ）

        // 書き直しの記録の取消は写す元にしない
        await AssertProblemAsync(await RewriteAsync(m.S.Physician, m.P1Encounter, m.P1, toP3Again), HttpStatusCode.Conflict, "rewrite-source-is-rewrite");

        // 元の取消から P1 へ写せる
        await RewriteOkAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord);
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_copying_the_same_voiding_into_two_encounters_at_the_same_time_makes_one_rewrite()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var p3 = await RegisterOkAsync(m.S.Clerk, Person(3));
        var p3Encounter = await CreateOkAsync(m.S.Clerk, CreateBody(p3.Id, m.S));

        var results = await Task.WhenAll(
            RewriteAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord),
            RewriteAsync(m.S.Physician, p3Encounter, p3.Id, m.WrongRecord));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        await AssertProblemAsync(Assert.Single(results, r => r.StatusCode != HttpStatusCode.Created), HttpStatusCode.Conflict, "rewrite-source-already-rewritten");
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM records.clinical_record WHERE rewrite_of_record_id = @r", ("r", Guid.Parse(m.WrongRecord))));
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_REQ323_4_sending_the_same_rewrite_twice_returns_the_same_record_and_one_audit()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion);
        var requestId = Guid.NewGuid();

        var first = await RewriteAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord, requestId);
        var again = await RewriteAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord, requestId);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created);
        Assert.Equal((string)(await JsonOf(first))!["recordId"]!, (string)(await JsonOf(again))!["recordId"]!);
        Assert.Equal(1L, await CountAdminAsync("SELECT count(*) FROM records.clinical_record WHERE rewrite_of_record_id = @r", ("r", Guid.Parse(m.WrongRecord))));
        Assert.Equal(1L, await CountAuditAsync(m.S.Tenant, "record.rewrite_source_copied", m.P1b));

        // 同じ requestId で写す元を変える（写す元なし）：409 request-id-reused（6.4 の手順2）
        var reused = await CreateRecordAsync(m.S.Physician, m.P1Encounter, m.P1, requestId);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ704_the_candidate_list_audits_each_returned_patient()
    {
        // 候補は別の患者の氏名・生年月日・取消の理由を返すので、返した患者ごとに監査を残す（8節）
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var p3 = await RegisterOkAsync(s.Clerk, Person(3));
        var (e2, r2, v2) = await FinalizedRecordOnNewEncounterAsync(s, p2.Id, "架空の記録2");
        var (e3, r3, v3) = await FinalizedRecordOnNewEncounterAsync(s, p3.Id, "架空の記録3");
        await VoidOkAsync(s.Physician, r2, p2.Id, e2, v2);
        await VoidOkAsync(s.Physician, r3, p3.Id, e3, v3);
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));

        var ids = await RewriteSourceIdsAsync(s.Physician, e1);

        Assert.Equal(new[] { r2, r3 }.OrderBy(x => x), ids.OrderBy(x => x));
        Assert.Equal(1L, await CountAuditAsync(s.Tenant, "record.rewrite_sources_listed", p2.Id));
        Assert.Equal(1L, await CountAuditAsync(s.Tenant, "record.rewrite_sources_listed", p3.Id));
        Assert.Equal(0L, await CountAuditAsync(s.Tenant, "record.rewrite_sources_listed", p1.Id));
    }

    // ---------- 下書きの破棄（HZ-105・HZ-108） ----------

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ105_HZ108_a_draft_written_on_the_wrong_encounter_can_be_discarded_with_a_reason_and_then_the_encounter_can_be_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var e1b = await CreateOkAsync(s.Clerk, CreateBody(p1b.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e1b, p1b.Id);
        revision = await SaveOkAsync(s.Physician, recordId, p1b.Id, e1b, revision, "誤った受付で書き始めた");
        await AssertProblemAsync(await CancelAsync(s.Clerk, e1b, p1b.Id, "架空の理由"), HttpStatusCode.Conflict, "encounter-has-records"); // 破棄の前は取り消せない
        var draftBefore = (string)(await ScalarAdminAsync("SELECT row_to_json(d)::text FROM records.record_draft d WHERE record_id = @r", ("r", Guid.Parse(recordId))))!;

        var result = await DiscardOkAsync(s.Physician, recordId, p1b.Id, e1b, 1, 1, revision, "架空の理由：誤った受付");

        Assert.Equal(recordId, (string)result["recordId"]!);
        Assert.Equal(1, (int)result["versionNumber"]!);
        Assert.NotNull(result["discardedAt"]);
        // 行を消さず、破棄の行を足す。下書きの行は変わらない
        Assert.Equal(draftBefore, (string)(await ScalarAdminAsync("SELECT row_to_json(d)::text FROM records.record_draft d WHERE record_id = @r", ("r", Guid.Parse(recordId))))!);
        Assert.Equal(1L, await CountDiscardsAsync(s.Tenant));
        Assert.Equal("架空の理由：誤った受付", await ScalarAdminAsync("SELECT reason FROM records.record_draft_discard WHERE record_id = @r", ("r", Guid.Parse(recordId))));
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT discarded_by FROM records.record_draft_discard WHERE record_id = @r", ("r", Guid.Parse(recordId))))!);
        Assert.Equal(1L, await CountAuditAsync(s.Tenant, "record.draft_discarded", p1b.Id));

        // 一覧に出さない
        var list = await ListRecordsOkAsync(s.Physician, e1b);
        Assert.Empty(list["myDrafts"]!.AsArray());
        Assert.Empty(list["finalizedVersions"]!.AsArray());

        // 受付を取り消せる
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e1b, p1b.Id, "架空の理由：別の患者の受付")).StatusCode);
        Assert.Equal("cancelled", await StatusOfAsync(s.Clerk, e1b));
    }

    [Fact]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ105_after_discarding_a_version_1_draft_a_new_record_can_be_started_on_the_same_encounter()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await CreateRecordAsync(s.Physician, e, p.Id)).StatusCode); // 生きている下書きがあれば 409 open-draft-exists
        await DiscardOkAsync(s.Physician, recordId, p.Id, e, 1, 1, revision);

        Assert.Equal(HttpStatusCode.Created, (await CreateRecordAsync(s.Physician, e, p.Id)).StatusCode); // 破棄した下書きしかない記録は数えない（6.5）
        Assert.Equal(2, await CountRecordsAsync(s.Tenant));
    }

    [Theory]
    [Trait("Hazard", "HZ-105")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("　")]
    [InlineData("over-500")]
    public async Task HZ105_discarding_with_an_empty_blank_or_too_long_reason_is_400_and_nothing_is_written(string reason)
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        var response = await DiscardAsync(s.Physician, recordId, p.Id, e, 1, 1, revision, reason switch { "null" => null, "over-500" => new string('理', 501), _ => reason });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "NFR-012-3")]
    [Trait("Hazard", "HZ-102")]
    public async Task HZ102_another_physician_cannot_discard_the_draft_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        var (other, _) = await SecondPhysicianAsync(s);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        await AssertProblemAsync(await DiscardAsync(other, recordId, p.Id, e, 1, 1, revision, "別の医師の破棄"), HttpStatusCode.Forbidden, "not-draft-author");
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-101")]
    [InlineData("other-patient")]
    [InlineData("other-encounter")]
    public async Task HZ101_NFR027_discarding_from_another_patients_screen_is_409_and_nothing_is_written(string which)
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e1b = await CreateOkAsync(s.Clerk, CreateBody(p1b.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e1b, p1b.Id);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        var response = which == "other-patient"
            ? await DiscardAsync(s.Physician, recordId, p1.Id, e1b, 1, 1, revision, "理由")
            : await DiscardAsync(s.Physician, recordId, p1b.Id, e1, 1, 1, revision, "理由");

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Fact]
    [Trait("Hazard", "HZ-110")]
    public async Task HZ110_discarding_with_a_stale_revision_is_409_and_the_newer_input_is_kept()
    {
        // 別のタブで保存が進んでいたのに、古い画面から破棄する：書き足した入力を黙って捨てない
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        await SaveOkAsync(s.Physician, recordId, p.Id, e, revision, "別のタブで書き足した");
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        await AssertProblemAsync(await DiscardAsync(s.Physician, recordId, p.Id, e, 1, 1, revision, "古い画面の破棄"), HttpStatusCode.Conflict, "draft-revision-conflict");
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Fact]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_a_discarded_draft_cannot_be_saved_or_finalized_and_a_finalized_draft_cannot_be_discarded()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        revision = await SaveOkAsync(s.Physician, recordId, p.Id, e, revision, "破棄する下書き");
        await DiscardOkAsync(s.Physician, recordId, p.Id, e, 1, 1, revision);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        await AssertProblemAsync(await SaveAsync(s.Physician, recordId, SaveBody(p.Id, e, revision, "破棄の後に書く")), HttpStatusCode.Conflict, "draft-discarded");
        await AssertProblemAsync(await FinalizeAsync(s.Physician, recordId, p.Id, e, revision), HttpStatusCode.Conflict, "draft-discarded");
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));

        // 確定した下書きは破棄できない
        var (fRecord, fVersion) = await FinalizedRecordAsync(s.Physician, e, p.Id, "確定した記録");
        _ = fVersion;
        var finalizedRevision = Convert.ToInt32(await ScalarAdminAsync("SELECT revision FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(fRecord))), System.Globalization.CultureInfo.InvariantCulture);
        var before2 = await RecordTablesFingerprintAsync(s.Tenant);
        await AssertProblemAsync(await DiscardAsync(s.Physician, fRecord, p.Id, e, 1, 1, finalizedRevision, "確定した下書きの破棄"), HttpStatusCode.Conflict, "draft-already-finalized");
        Assert.Equal(before2, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Fact]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_resending_the_discard_of_attempt_1_after_attempt_2_was_started_returns_200_and_does_not_discard_attempt_2()
    {
        // 6.5（PR #441 の臨床安全の推奨2）：本文で指した試みを対象にする
        var f = await OneFinalizedAsync();
        var (n, revision) = await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await DiscardOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, n, 1, revision, "架空の理由：一回目");
        await StartCorrectionOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId); // 別のタブで試み2を始めた
        var secondDraft = Assert.Single((await ListRecordsOkAsync(f.S.Physician, f.EncounterId))["myDrafts"]!.AsArray())!;
        Assert.Equal(2, (int)secondDraft["attemptNumber"]!); // 7.2：myDrafts は attemptNumber を返す。試み2を始めた後は 2
        var firstAttempt = 1; // 破棄の本文に送る試みの番号（試み1の送り直し）

        var resent = await DiscardAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, n, firstAttempt, revision, "架空の理由：一回目");

        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        Assert.Equal(1L, await CountDiscardsAsync(f.S.Tenant));
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM records.record_draft_discard WHERE record_id = @r AND attempt_number = 2", ("r", Guid.Parse(f.RecordId))));
        Assert.Single((await ListRecordsOkAsync(f.S.Physician, f.EncounterId))["myDrafts"]!.AsArray()); // 試み2は生きている
    }

    [Fact]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ105_discarding_an_attempt_that_does_not_exist_is_404()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        Assert.Equal(HttpStatusCode.NotFound, (await DiscardAsync(s.Physician, recordId, p.Id, e, 2, 1, revision, "理由")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DiscardAsync(s.Physician, recordId, p.Id, e, 1, 2, revision, "理由")).StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    // ---------- 監査とログに理由・本文・氏名が出ない ----------

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task REQ704_reasons_and_contents_do_not_appear_in_the_audit_or_the_logs()
    {
        var m = await MixupAsync();
        await VoidOkAsync(m.S.Physician, m.WrongRecord, m.P1b, m.P1bEncounter, m.WrongVersion, "取消理由ZQ7");
        var (rewritten, revision) = await RewriteOkAsync(m.S.Physician, m.P1Encounter, m.P1, m.WrongRecord);
        await DiscardOkAsync(m.S.Physician, rewritten, m.P1, m.P1Encounter, 1, 1, revision, "破棄理由ZQ7");

        foreach (var marker in new[] { "取消理由ZQ7", "破棄理由ZQ7", "P1の診察" })
        {
            Assert.False(await AuditRowsContainAsync(m.S.Tenant, marker), marker);
        }

        AssertLogsDoNotContain("取消理由ZQ7", "破棄理由ZQ7", "P1の診察", "架空　太郎");
    }

    private async Task<(string S, string O, string A, string P, DateTimeOffset ClinicalAt, string Row)> VoidVersionContentAsync(string versionId)
    {
        var row = await VersionRowAsync(versionId);
        var json = JsonNode.Parse(row)!;
        return ((string)json["subjective"]!, (string)json["objective"]!, (string)json["assessment"]!, (string)json["plan"]!,
            json["clinical_at"]!.GetValue<DateTimeOffset>(), row);
    }
}
