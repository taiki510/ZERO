using System.Net;
using System.Text.Json.Nodes;

using Microsoft.Extensions.DependencyInjection;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 確定した記録への追記（#548、リスクA）の受入試験：作成・保存・確定、元と一緒に出ること、患者の照合、拒む場面、書き手、医療機関の分離、監査。
/// 設計メモ record-addenda.md の 6・7・8節と 11.1。実装前の受入テスト。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue548AddendumAcceptanceTests : Issue548TestBase
{
    // ---------- REQ-322 の1・3：作成→保存→確定、元は変わらない ----------

    [Fact]
    [Trait("Req", "REQ-322-1")]
    [Trait("Req", "REQ-322-3")]
    [Trait("Hazard", "HZ-103")]
    public async Task REQ322_1_3_an_addendum_is_a_separate_record_that_goes_draft_to_final_and_leaves_the_original_rows_and_encounter_unchanged()
    {
        var f = await OneFinalizedAsync("元の訴え");
        var originalBefore = await OriginalRowsAsync(f.RecordId);
        var statusBefore = await StatusOfAsync(f.S.Clerk, f.EncounterId);
        var (second, secondStaff) = await SecondPhysicianAsync(f.S);

        var (addendumId, revision) = await CreateAddendumOkAsync(second, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        Assert.NotEqual(f.RecordId, addendumId);
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.clinical_record WHERE id = @i AND record_type = 'physician_addendum' AND addendum_of_record_id = @o AND addendum_of_version_id = @v AND addendum_of_version_number = 1 AND patient_id = @p AND author = @a",
            ("i", Guid.Parse(addendumId)), ("o", Guid.Parse(f.RecordId)), ("v", Guid.Parse(f.VersionId)), ("p", Guid.Parse(f.PatientId)), ("a", secondStaff.StaffId)));
        var clinicalAtAtCreate = await ScalarAdminAsync("SELECT clinical_at FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(addendumId)));

        revision = await SaveAddendumOkAsync(second, addendumId, f.PatientId, f.EncounterId, revision);
        var response = await FinalizeAsync(second, addendumId, f.PatientId, f.EncounterId, revision);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var finalized = (await JsonOf(response))!;

        // 追記の版：書いた職員・確定した職員・確定の日時が残る。診療の日時は作成のときのまま
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.record_version WHERE id = @v AND record_id = @r AND version_number = 1 AND author = @a AND finalized_by = @a AND finalized_at IS NOT NULL",
            ("v", Guid.Parse((string)finalized["versionId"]!)), ("r", Guid.Parse(addendumId)), ("a", secondStaff.StaffId)));
        Assert.Equal(clinicalAtAtCreate, await ScalarAdminAsync("SELECT clinical_at FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(addendumId))));
        // 元の行（記録・下書き・版の全列）、受付の状態は変わらない
        Assert.Equal(originalBefore, await OriginalRowsAsync(f.RecordId));
        Assert.Equal(statusBefore, await StatusOfAsync(f.S.Clerk, f.EncounterId));
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(f.RecordId))));
    }

    [Fact]
    [Trait("Req", "REQ-322-1")]
    public async Task REQ322_1_a_save_of_an_addendum_with_clinicalAt_is_400_and_a_save_without_it_keeps_the_creation_time()
    {
        var f = await OneFinalizedAsync();
        var (addendumId, revision) = await CreateAddendumOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var before = await ScalarAdminAsync("SELECT clinical_at FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(addendumId)));

        var body = AddendumSaveBody(f.PatientId, f.EncounterId, revision);
        body["clinicalAt"] = DateTimeOffset.UtcNow.AddDays(-3).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        await AssertProblemAsync(await SaveAsync(f.S.Physician, addendumId, body), HttpStatusCode.BadRequest, "addendum-clinical-at-fixed");

        await SaveAddendumOkAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, revision);
        Assert.Equal(before, await ScalarAdminAsync("SELECT clinical_at FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(addendumId))));
    }

    [Fact]
    [Trait("Req", "REQ-322-1")]
    public async Task REQ322_1_an_addendum_with_all_four_fields_blank_cannot_be_finalized()
    {
        var f = await OneFinalizedAsync();
        var (addendumId, revision) = await CreateAddendumOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        var response = await FinalizeAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, revision);

        Assert.True((int)response.StatusCode is 400 or 409, $"全部が空の追記の確定が {(int)response.StatusCode}");
        Assert.Equal(0, await CountAdminAsync("SELECT count(*) FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(addendumId))));
    }

    [Fact]
    [Trait("Req", "REQ-322-1")]
    public async Task REQ322_1_an_addendum_can_be_finalized_on_another_day_and_while_a_prescription_or_order_draft_is_open_and_does_not_move_the_encounter()
    {
        var f = await OneFinalizedAsync();
        // 受付の診療日を前の日にする（追記の確定は受付の診療日と照らさない。3.5）
        await ScalarAdminAsync("WITH u AS (UPDATE reception.encounter SET service_date = service_date - 3 WHERE id = @i RETURNING 1) SELECT count(*) FROM u", ("i", Guid.Parse(f.EncounterId)));
        var statusBefore = await StatusOfAsync(f.S.Clerk, f.EncounterId);
        var (addendumId, revision) = await CreateAddendumOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var createdAt = await ScalarAdminAsync("SELECT clinical_at FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(addendumId)));
        revision = await SaveAddendumOkAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, revision);

        var response = await FinalizeAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, revision);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(createdAt, await ScalarAdminAsync("SELECT clinical_at FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(addendumId))));
        Assert.Equal(statusBefore, await StatusOfAsync(f.S.Clerk, f.EncounterId));
    }

    // ---------- REQ-322 の2：元を開くと追記が一緒に出る ----------

    [Fact]
    [Trait("Req", "REQ-322-2")]
    [Trait("Hazard", "HZ-103")]
    public async Task REQ322_2_the_encounter_list_shows_the_addendum_under_the_original_and_not_as_its_own_row()
    {
        var f = await OneFinalizedAsync("元の訴え");
        var (second, secondStaff) = await SecondPhysicianAsync(f.S);
        var (addendumId, addendumVersion) = await FinalizedAddendumAsync(second, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "追記の本文");

        var list = await ListRecordsOkAsync(f.S.Physician, f.EncounterId);

        var row = Assert.Single(list["finalizedVersions"]!.AsArray())!; // 追記が独立の行として出ない
        Assert.Equal(f.RecordId, (string)row["recordId"]!);
        var addendum = Assert.Single(row["addenda"]!.AsArray())!;
        Assert.Equal(addendumId, (string)addendum["recordId"]!);
        Assert.Equal(addendumVersion, (string)addendum["versionId"]!);
        Assert.Equal(1, (int)addendum["versionNumber"]!);
        Assert.Equal(1, (int)addendum["addendumOfVersionNumber"]!);
        Assert.Equal(secondStaff.StaffId.ToString(), (string)addendum["author"]!["staffId"]!);
        Assert.Equal(secondStaff.StaffId.ToString(), (string)addendum["finalizedBy"]!["staffId"]!);
        Assert.NotNull(addendum["finalizedAt"]);
        Assert.Equal("追記の本文", (string)addendum["subjective"]!);
        Assert.Null(addendum["voiding"]);
        Assert.Equal("元の訴え", (string)row["subjective"]!);
    }

    [Fact]
    [Trait("Req", "REQ-322-2")]
    public async Task REQ322_2_drafts_of_addenda_are_listed_with_the_original_they_belong_to_and_other_drafts_carry_no_content()
    {
        var f = await OneFinalizedAsync();
        var (second, _) = await SecondPhysicianAsync(f.S);
        var (mine, revision) = await CreateAddendumOkAsync(second, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await SaveAddendumOkAsync(second, mine, f.PatientId, f.EncounterId, revision, "自分の追記の下書き");

        var own = await ListRecordsOkAsync(second, f.EncounterId);
        var myDraft = Assert.Single(own["myDrafts"]!.AsArray())!;
        Assert.Equal(f.RecordId, (string)myDraft["addendumOf"]!["recordId"]!);
        Assert.Equal(1, (int)myDraft["addendumOf"]!["versionNumber"]!);

        var theirs = await ListRecordsRawAsync(f.S.Physician, f.EncounterId);
        var otherDraft = Assert.Single(JsonNode.Parse(theirs)!["otherDrafts"]!.AsArray())!;
        Assert.Equal(f.RecordId, (string)otherDraft["addendumOfRecordId"]!);
        Assert.DoesNotContain("自分の追記の下書き", theirs, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-322-2")]
    public async Task REQ322_2_the_history_list_shows_addenda_under_the_original_and_hides_voided_ones_unless_asked()
    {
        var f = await OneFinalizedAsync("元の訴え");
        var (kept, _) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "残す追記");
        var (voided, voidedVersion) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "取消す追記");
        await VoidOkAsync(f.S.Physician, voided, f.PatientId, f.EncounterId, voidedVersion);

        var history = await HistoryOkAsync(f.S.Physician, f.PatientId);
        var row = Assert.Single(history["records"]!.AsArray())!; // 追記は独立の行にならない
        Assert.Equal(f.RecordId, (string)row["recordId"]!);
        Assert.Equal(kept, (string)Assert.Single(row["addenda"]!.AsArray())!["recordId"]!);
        Assert.Equal(1, (int)row["voidedAddendumCount"]!);
        Assert.DoesNotContain("取消す追記", await HistoryRawAsync(f.S.Physician, f.PatientId), StringComparison.Ordinal);

        var all = await HistoryOkAsync(f.S.Physician, f.PatientId, "?includeVoided=true");
        var addenda = Assert.Single(all["records"]!.AsArray())!["addenda"]!.AsArray();
        Assert.Equal(2, addenda.Count);
        Assert.NotNull(addenda.Single(a => (string)a!["recordId"]! == voided)!["voiding"]);
        Assert.Null(addenda.Single(a => (string)a!["recordId"]! == kept)!["voiding"]);
    }

    private static async Task<string> HistoryRawAsync(Browser browser, string patientId, string query = "") =>
        await (await HistoryAsync(browser, patientId, query)).Content.ReadAsStringAsync(Ct);

    [Fact]
    [Trait("Req", "REQ-322-2")]
    public async Task REQ322_2_the_history_list_does_not_accept_the_addendum_type_as_a_filter()
    {
        var f = await OneFinalizedAsync();
        await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        Assert.Equal(HttpStatusCode.BadRequest, (await HistoryAsync(f.S.Physician, f.PatientId, "?recordType=physician_addendum")).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-322-2")]
    public async Task REQ322_2_the_version_list_of_the_original_names_its_addenda_and_the_version_list_of_the_addendum_names_the_original()
    {
        var f = await OneFinalizedAsync();
        var (addendumId, addendumVersion) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        var original = await VersionsOkAsync(f.S.Physician, f.RecordId);
        Assert.Null(original["addendumOf"]);
        var entry = Assert.Single(original["addenda"]!.AsArray())!;
        Assert.Equal(addendumId, (string)entry["recordId"]!);
        Assert.Equal(1, (int)entry["addendumOfVersionNumber"]!);
        Assert.Equal("current", (string)entry["status"]!);
        Assert.NotEqual(v2, f.VersionId);

        var addendum = await VersionsOkAsync(f.S.Physician, addendumId);
        Assert.Equal("physician_addendum", (string)addendum["recordType"]!);
        Assert.Equal(f.RecordId, (string)addendum["addendumOf"]!["recordId"]!);
        Assert.Equal(1, (int)addendum["addendumOf"]!["versionNumber"]!);
        Assert.Equal(HttpStatusCode.OK, (await VersionAsync(f.S.Physician, addendumId, addendumVersion)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-322-2")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-103")]
    public async Task REQ322_2_an_addendum_is_shown_only_with_its_own_original_not_with_other_records_of_the_same_patient_or_of_the_same_reading_patient()
    {
        // 同じ患者 P1 の記録 A・B。追記は A にだけ。P1'（P1 と同じ読み）の記録にも追記を付ける
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (eA, rA, vA) = await FinalizedRecordOnNewEncounterAsync(s, p1.Id, "記録Aの訴え");
        var (eB, rB, _) = await FinalizedRecordOnNewEncounterAsync(s, p1.Id, "記録Bの訴え", s.Diabetes);
        var (ePrime, rPrime, vPrime) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "別の患者の訴え");
        var (addendumA, _) = await FinalizedAddendumAsync(s.Physician, rA, p1.Id, eA, vA, "Aだけへの追記の本文");
        var (addendumPrime, _) = await FinalizedAddendumAsync(s.Physician, rPrime, p1b.Id, ePrime, vPrime, "別の患者への追記の本文");

        // 過去の記録の一覧：A の行には自分の追記だけ、B の行には追記がない
        var history = await HistoryOkAsync(s.Physician, p1.Id);
        var rows = history["records"]!.AsArray();
        Assert.Equal(2, rows.Count);
        var rowA = rows.Single(r => (string)r!["recordId"]! == rA)!;
        var rowB = rows.Single(r => (string)r!["recordId"]! == rB)!;
        Assert.Equal(addendumA, (string)Assert.Single(rowA["addenda"]!.AsArray())!["recordId"]!);
        Assert.Empty(rowB["addenda"]!.AsArray());
        // P1 の一覧に P1' の追記の ID と本文が出ない
        var raw = await HistoryRawAsync(s.Physician, p1.Id);
        Assert.DoesNotContain(addendumPrime, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("別の患者への追記の本文", raw, StringComparison.Ordinal);

        // B の受付ごとの一覧と版の一覧にも追記が出ない
        Assert.Empty(AddendaOfOriginal(await ListRecordsOkAsync(s.Physician, eB), rB));
        Assert.Empty((await VersionsOkAsync(s.Physician, rB))["addenda"]!.AsArray());
        // 対照：A 側は受付ごとの一覧でも自分の追記が出る
        Assert.Equal(addendumA, (string)Assert.Single(AddendaOfOriginal(await ListRecordsOkAsync(s.Physician, eA), rA))!["recordId"]!);
    }

    [Theory]
    [Trait("Req", "REQ-322-2")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse, true)]
    [InlineData(Role.Dietitian, true)]
    [InlineData(Role.Clerk, false)]
    public async Task REQ322_2_REQ701_nurses_and_dietitians_read_addenda_with_the_original_and_clerks_cannot(Role role, bool allowed)
    {
        var f = await OneFinalizedAsync();
        var (addendumId, _) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var (reader, _) = await LoginStaffAsync(f.S.Tenant, "test-user-21", "架空 読み手", role);

        var history = await HistoryAsync(reader, f.PatientId);
        var versions = await VersionsAsync(reader, f.RecordId);

        if (allowed)
        {
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
            Assert.Equal(addendumId, (string)(await JsonOf(history))!["records"]![0]!["addenda"]![0]!["recordId"]!);
            Assert.Equal(HttpStatusCode.OK, versions.StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, history.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, versions.StatusCode);
        }
    }

    // ---------- 患者の照合（共通の【患者の照合】。HZ-101） ----------

    [Fact]
    [Trait("Hazard", "HZ-101")]
    public async Task HZ101_creating_an_addendum_with_the_other_patients_id_or_encounter_is_409_record_context_mismatch_and_writes_nothing()
    {
        // P1・P1'（同じ読みの別の患者）。P1' の記録に、P1 の ID を入れて追記を作る
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e1, _, _) = await FinalizedRecordOnNewEncounterAsync(s, p1.Id);
        var (e1b, r1b, v1b) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id);
        var before = await RecordTablesFingerprintAsync(s.Tenant);
        var auditBefore = await CountSucceededAuditAsync(s.Tenant, "record.addendum_created");
        var denialsBefore = await DenialsAsync(s.Tenant);

        await AssertProblemAsync(await CreateAddendumAsync(s.Physician, r1b, p1.Id, e1b, v1b), HttpStatusCode.Conflict, "record-context-mismatch");
        await AssertProblemAsync(await CreateAddendumAsync(s.Physician, r1b, p1b.Id, e1, v1b), HttpStatusCode.Conflict, "record-context-mismatch");

        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
        Assert.Equal(auditBefore, await CountSucceededAuditAsync(s.Tenant, "record.addendum_created"));
        Assert.Equal(0, await CountAddendaAsync(s.Tenant));
        Assert.True(await DenialsAsync(s.Tenant) > denialsBefore, "照合の拒否が記録に残っていない");
    }

    [Fact]
    [Trait("Hazard", "HZ-101")]
    public async Task HZ101_saving_and_finalizing_an_addendum_with_another_patient_is_409_and_writes_nothing()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e1, _, _) = await FinalizedRecordOnNewEncounterAsync(s, p1.Id);
        var (e1b, r1b, v1b) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id);
        var (addendumId, revision) = await CreateAddendumOkAsync(s.Physician, r1b, p1b.Id, e1b, v1b);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        await AssertProblemAsync(await SaveAsync(s.Physician, addendumId, AddendumSaveBody(p1.Id, e1b, revision)), HttpStatusCode.Conflict, "record-context-mismatch");
        await AssertProblemAsync(await SaveAsync(s.Physician, addendumId, AddendumSaveBody(p1b.Id, e1, revision)), HttpStatusCode.Conflict, "record-context-mismatch");
        await AssertProblemAsync(await FinalizeAsync(s.Physician, addendumId, p1.Id, e1b, revision), HttpStatusCode.Conflict, "record-context-mismatch");

        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    // ---------- 拒む場面（6.1 の手順） ----------

    [Fact]
    [Trait("Req", "REQ-322-1")]
    public async Task REQ322_1_an_addendum_to_a_record_that_is_not_finalized_is_409_record_not_finalized()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, _) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        var before = await RecordTablesFingerprintAsync(s.Tenant);

        await AssertProblemAsync(await CreateAddendumAsync(s.Physician, recordId, p.Id, e, Guid.NewGuid().ToString()), HttpStatusCode.Conflict, "record-not-finalized");

        Assert.Equal(before, await RecordTablesFingerprintAsync(s.Tenant));
    }

    [Fact]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_an_addendum_to_a_voided_record_is_409_record_voided()
    {
        var f = await OneFinalizedAsync();
        await VoidOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        await AssertProblemAsync(await CreateAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId), HttpStatusCode.Conflict, "record-voided");

        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-322-1")]
    public async Task REQ322_1_an_addendum_to_an_addendum_is_409_addendum_target_not_allowed()
    {
        var f = await OneFinalizedAsync();
        var (addendumId, addendumVersion) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        await AssertProblemAsync(await CreateAddendumAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, addendumVersion), HttpStatusCode.Conflict, "addendum-target-not-allowed");

        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_an_addendum_on_a_version_that_is_not_the_latest_is_409_version_not_latest_without_content()
    {
        var f = await OneFinalizedAsync("元の訴え");
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, s: "訂正後の訴え");
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        var response = await CreateAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "version-not-latest");
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("訂正後の訴え", body, StringComparison.Ordinal);
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
        Assert.Equal(HttpStatusCode.Created, (await CreateAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, v2)).StatusCode); // 対照
    }

    [Fact]
    [Trait("Req", "REQ-322-1")]
    public async Task REQ322_1_a_second_open_addendum_draft_of_the_same_doctor_on_the_same_original_is_409_but_another_doctor_can_start_one()
    {
        var f = await OneFinalizedAsync();
        var (first, _) = await CreateAddendumOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        var again = await CreateAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        await AssertProblemAsync(again, HttpStatusCode.Conflict, "open-draft-exists");
        Assert.Contains(first, await again.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1, await CountAddendaAsync(f.S.Tenant));
        var (second, _) = await SecondPhysicianAsync(f.S);
        await CreateAddendumOkAsync(second, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        Assert.Equal(2, await CountAddendaAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-322-1")]
    public async Task REQ322_1_resending_the_same_request_id_returns_the_same_addendum_and_a_different_original_with_it_is_409_request_id_reused()
    {
        var f = await OneFinalizedAsync();
        var (_, otherRecord, otherVersion) = await FinalizedRecordOnNewEncounterAsync(f.S, f.PatientId, "同じ患者の別の記録", f.S.Diabetes);
        var requestId = Guid.NewGuid();

        var first = await CreateAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, requestId);
        var resent = await CreateAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, requestId);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        Assert.Equal((string)(await JsonOf(first))!["recordId"]!, (string)(await JsonOf(resent))!["recordId"]!);
        Assert.Equal(1, await CountAddendaAsync(f.S.Tenant));
        var otherEncounter = (string)(await ScalarAdminAsync("SELECT encounter_id::text FROM records.clinical_record WHERE id = @r", ("r", Guid.Parse(otherRecord))))!;
        await AssertProblemAsync(await CreateAddendumAsync(f.S.Physician, otherRecord, f.PatientId, otherEncounter, otherVersion, requestId), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, await CountAddendaAsync(f.S.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-322-1")]
    [InlineData("missing-base-version")]
    [InlineData("base-version-not-a-guid")]
    [InlineData("missing-request-id")]
    [InlineData("unknown-field")]
    public async Task REQ322_1_invalid_addendum_input_is_400_and_nothing_is_written(string defect)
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
            case "missing-base-version": body.Remove("baseVersionId"); break;
            case "base-version-not-a-guid": body["baseVersionId"] = "not-a-guid"; break;
            case "missing-request-id": body.Remove("requestId"); break;
            case "unknown-field": body["recordType"] = "physician_soap"; break;
        }

        var response = await f.S.Physician.PostAsync($"{Rec}/{f.RecordId}/addenda", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountAddendaAsync(f.S.Tenant));
    }

    // ---------- 書き手と権限（3.2・8節） ----------

    [Fact]
    [Trait("Req", "REQ-322-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task REQ322_1_only_the_writer_of_an_addendum_can_save_finalize_correct_void_or_discard_it_and_a_doctor_who_is_not_the_writer_of_the_original_can_add_one()
    {
        var f = await OneFinalizedAsync();
        var (second, _) = await SecondPhysicianAsync(f.S);
        var (addendumId, revision) = await CreateAddendumOkAsync(second, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var draftBefore = await RecordTablesFingerprintAsync(f.S.Tenant);

        // 元の書き手でも、追記の書き手でなければ何もできない
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(f.S.Physician, addendumId, AddendumSaveBody(f.PatientId, f.EncounterId, revision))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await FinalizeAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DiscardAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, 1, 1, revision, "架空の理由")).StatusCode);
        Assert.Equal(draftBefore, await RecordTablesFingerprintAsync(f.S.Tenant));

        revision = await SaveAddendumOkAsync(second, addendumId, f.PatientId, f.EncounterId, revision);
        var finalized = await FinalizeAsync(second, addendumId, f.PatientId, f.EncounterId, revision);
        var addendumVersion = (string)(await JsonOf(finalized))!["versionId"]!;
        var afterFinal = await RecordTablesFingerprintAsync(f.S.Tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await StartCorrectionAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, addendumVersion)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await VoidAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, addendumVersion, "架空の理由")).StatusCode);
        Assert.Equal(afterFinal, await RecordTablesFingerprintAsync(f.S.Tenant));
        Assert.True(await DenialsAsync(f.S.Tenant) >= 5, "拒否が記録に残っていない");
    }

    [Theory]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    public async Task REQ701_staff_other_than_doctors_cannot_create_an_addendum(Role role)
    {
        var f = await OneFinalizedAsync();
        var (other, _) = await LoginStaffAsync(f.S.Tenant, "test-user-31", "架空 他職種", role);
        var before = await RecordTablesFingerprintAsync(f.S.Tenant);

        var response = await CreateAddendumAsync(other, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, await RecordTablesFingerprintAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task REQ703_an_addendum_of_another_tenants_record_is_404_with_the_same_body_as_an_unknown_id_and_its_addenda_cannot_be_read_or_written()
    {
        var a = await OneFinalizedAsync();
        var (addendumId, revision) = await CreateAddendumOkAsync(a.S.Physician, a.RecordId, a.PatientId, a.EncounterId, a.VersionId);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var before = await RecordTablesFingerprintAsync(a.S.Tenant);

        var foreign = await CreateAddendumAsync(b.Physician, a.RecordId, a.PatientId, a.EncounterId, a.VersionId);
        var unknown = await CreateAddendumAsync(b.Physician, Guid.NewGuid().ToString(), a.PatientId, a.EncounterId, a.VersionId);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.True(Zero.Api.Tests.TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct)));

        // 追記の ID で書く・読む
        var save = await SaveAsync(b.Physician, addendumId, AddendumSaveBody(a.PatientId, a.EncounterId, revision));
        var read = await VersionsAsync(b.Physician, addendumId);
        var unknownRead = await VersionsAsync(b.Physician, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, save.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.True(Zero.Api.Tests.TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await read.Content.ReadAsStringAsync(Ct), await unknownRead.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(before, await RecordTablesFingerprintAsync(a.S.Tenant));
    }

    // ---------- 元の訂正・取消との関係（3.3・3.4・6.4） ----------

    [Fact]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_an_original_with_a_live_addendum_cannot_be_voided_until_the_addendum_is_voided_or_discarded()
    {
        var f = await OneFinalizedAsync();
        var (second, secondStaff) = await SecondPhysicianAsync(f.S);

        // 確定前の追記の下書き（生きている）
        var (draftId, draftRevision) = await CreateAddendumOkAsync(second, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var refused = await VoidAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "架空の理由：別の患者に書いた");
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "record-has-live-addenda");
        var body = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!;
        Assert.Contains(draftId, body.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(secondStaff.StaffId.ToString(), body.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(0, await CountVoidingsAsync(f.S.Tenant));

        // 破棄すると、確定した追記へ。確定した追記も生きている
        await DiscardOkAsync(second, draftId, f.PatientId, f.EncounterId, 1, 1, draftRevision);
        var (addendumId, addendumVersion) = await FinalizedAddendumAsync(second, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await AssertProblemAsync(await VoidAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "架空の理由"), HttpStatusCode.Conflict, "record-has-live-addenda");
        Assert.Equal(0, await CountVoidingsAsync(f.S.Tenant));

        // 追記の書き手が取消した後は、元を取消せる
        await VoidOkAsync(second, addendumId, f.PatientId, f.EncounterId, addendumVersion);
        await VoidOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        Assert.Equal(2, await CountVoidingsAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-322-3")]
    public async Task REQ322_3_an_original_with_an_addendum_can_still_be_corrected_and_the_addendum_keeps_pointing_at_version_1()
    {
        var f = await OneFinalizedAsync();
        var (addendumId, _) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);

        var entry = Assert.Single((await VersionsOkAsync(f.S.Physician, f.RecordId))["addenda"]!.AsArray())!;
        Assert.Equal(addendumId, (string)entry["recordId"]!);
        Assert.Equal(1, (int)entry["addendumOfVersionNumber"]!);
        Assert.Equal(2, (int)(await VersionsOkAsync(f.S.Physician, f.RecordId))["versions"]!.AsArray().Max(v => (int)v!["versionNumber"]!));
    }

    [Fact]
    [Trait("Req", "REQ-322-1")]
    public async Task REQ322_1_a_correction_of_an_addendum_keeps_its_original_version_and_a_voided_addendum_is_shown_as_voided_under_the_original()
    {
        var f = await OneFinalizedAsync();
        var (addendumId, addendumVersion) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        var corrected = await CorrectOkAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, addendumVersion, "架空の理由：追記の誤記", "訂正した追記");
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.clinical_record WHERE id = @i AND addendum_of_version_number = 1", ("i", Guid.Parse(addendumId))));

        await VoidOkAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, corrected);

        var entry = Assert.Single(AddendaOfOriginal(await ListRecordsOkAsync(f.S.Physician, f.EncounterId), f.RecordId))!;
        Assert.NotNull(entry["voiding"]);
        Assert.Equal("voided", (string)(await VersionsOkAsync(f.S.Physician, f.RecordId))["addenda"]![0]!["status"]!);
    }

    // ---------- 会計連携・受付（3.6・4.2）と監査（8節） ----------

    [Fact]
    [Trait("Req", "REQ-505-1")]
    public async Task REQ505_1_finalizing_voiding_and_discarding_addenda_do_not_change_the_billing_facts_of_the_encounter_or_its_status()
    {
        var f = await OneFinalizedAsync();
        var factsBefore = await FactsAsync(f.S.Tenant, f.EncounterId);
        var statusBefore = await StatusOfAsync(f.S.Clerk, f.EncounterId);

        var (a1, v1) = await FinalizedAddendumAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        Assert.Equal(factsBefore, await FactsAsync(f.S.Tenant, f.EncounterId));
        await VoidOkAsync(f.S.Physician, a1, f.PatientId, f.EncounterId, v1);
        var (draft, revision) = await CreateAddendumOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await DiscardOkAsync(f.S.Physician, draft, f.PatientId, f.EncounterId, 1, 1, revision);

        Assert.Equal(factsBefore, await FactsAsync(f.S.Tenant, f.EncounterId));
        Assert.Equal(statusBefore, await StatusOfAsync(f.S.Clerk, f.EncounterId));
    }

    private async Task<Dictionary<string, string?>> FactsAsync(TestTenant tenant, string encounterId)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().BeginAsync(Ct);
        var facts = await scope.ServiceProvider.GetRequiredService<IEncounterRecordFacts>()
            .GetAsync(new EncounterId(Guid.Parse(encounterId)), Ct);
        return facts.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(facts)?.ToString(), StringComparer.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task REQ702_creating_an_addendum_is_audited_with_the_original_patient_and_the_addendum_record_and_without_any_text()
    {
        var f = await OneFinalizedAsync("元の訴え");
        var (addendumId, revision) = await CreateAddendumOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await SaveAddendumOkAsync(f.S.Physician, addendumId, f.PatientId, f.EncounterId, revision, "追記の秘密の本文");

        Assert.Equal(1, await CountSucceededAuditAsync(f.S.Tenant, "record.addendum_created"));
        Assert.Equal(1, await CountAdminAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'record.addendum_created' AND patient_id = @p AND target_id = @r",
            ("t", f.S.Tenant.Id), ("p", Guid.Parse(f.PatientId)), ("r", Guid.Parse(addendumId))));
        Assert.Equal(0, await CountAdminAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND (row_to_json(audit_entry)::text LIKE '%追記の秘密の本文%' OR row_to_json(audit_entry)::text LIKE '%元の訴え%')", ("t", f.S.Tenant.Id)));
    }
}