using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 版の閲覧（#422、リスクA。REQ-324 の1・2の前半、REQ-704）と、過去の記録の一覧の取消・訂正の印（REQ-323 の2、REQ-302 の3。#424 からの引き継ぎ）の受入試験。実装より先に qa が書いた。
/// 設計メモ docs/specs/record-corrections.md の 3.5・7.3・7.4・8節・12.1。過去の記録の一覧（GET /api/record-history/{patientId}）は #424（PR #437）で入る。
/// 危険事象：HZ-103（確定した中身が後から変わる）・HZ-108（取消した別の患者の内容が普通の記録として出る）・HZ-006（別の患者の記録を見る）。
/// 推測した点は <see cref="Issue422TestBase"/> の冒頭。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue422VersionsAndHistoryTests : Issue422TestBase
{
    // ---------- 版の一覧と中身（7.3） ----------

    [Fact]
    [Trait("Req", "REQ-324-1")]
    [Trait("Req", "REQ-324-2")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ324_1_2_every_version_is_listed_with_status_and_opens_with_the_content_as_finalized()
    {
        var f = await OneFinalizedAsync("版1の訴え");
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "架空の理由：一回目", "版2の訴え");
        var v3 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, v2, "架空の理由：二回目", "版3の訴え");

        var list = await VersionsOkAsync(f.S.Physician, f.RecordId);

        Assert.Equal(f.PatientId, (string)list["patientId"]!);
        Assert.Equal(f.RecordId, (string)list["recordId"]!);
        Assert.Equal(f.EncounterId, (string)list["encounterId"]!);
        Assert.Equal("physician_soap", (string)list["recordType"]!);
        Assert.Null(list["voiding"]);
        Assert.Null(list["rewriteOf"]);
        var versions = list["versions"]!.AsArray();
        Assert.Equal([3, 2, 1], versions.Select(v => (int)v!["versionNumber"]!).ToArray()); // 版の番号の大きい順
        Assert.Equal(["current", "superseded", "superseded"], versions.Select(v => (string)v!["status"]!).ToArray());
        Assert.Equal(v3, (string)versions[1]!["supersededByVersionId"]!);
        Assert.Equal(v2, (string)versions[2]!["supersededByVersionId"]!);
        Assert.Null(versions[0]!["supersededByVersionId"]);
        Assert.Equal("架空の理由：二回目", (string)versions[0]!["correctionReason"]!);
        Assert.Null(versions[2]!["correctionReason"]);
        Assert.Equal(f.S.PhysicianStaff.StaffId.ToString(), (string)versions[0]!["finalizedBy"]!["staffId"]!);
        Assert.NotNull(versions[0]!["finalizedAt"]);
        Assert.DoesNotContain("版1の訴え", await (await VersionsAsync(f.S.Physician, f.RecordId)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 一覧は中身を返さない

        // どの版も確定した時点の中身のまま
        foreach (var (versionId, text) in new[] { (f.VersionId, "版1の訴え"), (v2, "版2の訴え"), (v3, "版3の訴え") })
        {
            var response = await VersionAsync(f.S.Physician, f.RecordId, versionId);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            var body = JsonNode.Parse(raw)!;
            Assert.Equal(text, (string)body["subjective"]!);
            Assert.Equal("架空の所見", (string)body["objective"]!);
            Assert.Equal(f.PatientId, (string)body["patientId"]!);
            Assert.Equal(versionId, (string)body["versionId"]!);
            Assert.NotNull(body["lastDraftedAt"]);
            Assert.NotNull(body["patientDemographicsVersion"]);
            Assert.NotNull(body["clinicalAt"]);
            var row = JsonNode.Parse(await VersionRowAsync(versionId))!;
            Assert.Equal((string)row["subjective"]!, (string)body["subjective"]!);
            Assert.Equal(row["clinical_at"]!.GetValue<DateTimeOffset>(), body["clinicalAt"]!.GetValue<DateTimeOffset>());
        }
    }

    [Fact]
    [Trait("Req", "REQ-324-1")]
    [Trait("Req", "REQ-323-2")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ324_1_a_voided_record_shows_the_voiding_and_only_the_voided_version_is_voided()
    {
        var f = await OneFinalizedAsync();
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId);
        await VoidOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, v2, "架空の理由：取り違え");

        var list = await VersionsOkAsync(f.S.Physician, f.RecordId);

        Assert.Equal("架空の理由：取り違え", (string)list["voiding"]!["reason"]!);
        Assert.Equal(f.S.PhysicianStaff.StaffId.ToString(), (string)list["voiding"]!["voidedBy"]!["staffId"]!);
        Assert.NotNull(list["voiding"]!["voidedAt"]);
        Assert.Equal(["voided", "superseded"], list["versions"]!.AsArray().Select(v => (string)v!["status"]!).ToArray()); // 取消したときの版だけが voided（7.3）
    }

    [Fact]
    [Trait("Req", "REQ-324-1")]
    [Trait("Req", "REQ-323-4")]
    public async Task REQ324_1_a_rewritten_record_shows_its_rewrite_source()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e1b, wrong, wrongVersion) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1の診察");
        await VoidOkAsync(s.Physician, wrong, p1b.Id, e1b, wrongVersion);
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var (rewritten, revision) = await RewriteOkAsync(s.Physician, e1, p1.Id, wrong);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, rewritten, p1.Id, e1, revision)).StatusCode);

        var list = await VersionsOkAsync(s.Physician, rewritten);

        Assert.Equal(p1.Id, (string)list["patientId"]!);
        Assert.Equal(wrong, (string)list["rewriteOf"]!["recordId"]!);
    }

    [Theory]
    [Trait("Req", "REQ-324-1")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse, true)]
    [InlineData(Role.Dietitian, true)]
    [InlineData(Role.Clerk, false)]
    [InlineData(Role.Admin, false)]
    public async Task REQ324_1_versions_are_readable_by_professions_that_may_read_history_and_403_for_others(Role role, bool allowed)
    {
        var f = await OneFinalizedAsync();
        var (browser, _) = await LoginStaffAsync(f.S.Tenant, "test-user-31", "架空 職員", role);

        var list = await VersionsAsync(browser, f.RecordId);
        var one = await VersionAsync(browser, f.RecordId, f.VersionId);

        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, one.StatusCode);
        if (!allowed) Assert.DoesNotContain("架空の訴え", await one.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-324-1")]
    public async Task REQ324_1_a_signed_out_request_to_the_versions_is_401()
    {
        var f = await OneFinalizedAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await VersionsAsync(NewBrowser(), f.RecordId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await VersionAsync(NewBrowser(), f.RecordId, f.VersionId)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    [Trait("Hazard", "HZ-006")]
    public async Task HZ006_REQ703_a_version_of_another_tenant_or_of_another_record_is_404_like_an_unknown_id()
    {
        var a = await OneFinalizedAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (_, otherRecord, otherVersion) = await FinalizedRecordOnNewEncounterAsync(a.S, a.PatientId, "同じ患者の別の記録", a.S.Diabetes);
        _ = otherRecord;
        await VersionsOkAsync(a.S.Physician, a.RecordId); // 対照：自分の医療機関の記録は読める（口がないだけの 404 で通らないように）

        var foreignList = await VersionsAsync(b.Physician, a.RecordId);
        var unknownList = await VersionsAsync(b.Physician, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, foreignList.StatusCode);
        Assert.True(Zero.Api.Tests.TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await foreignList.Content.ReadAsStringAsync(Ct), await unknownList.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.NotFound, (await VersionAsync(b.Physician, a.RecordId, a.VersionId)).StatusCode);

        // 別の記録の版を、この記録の版として開く：404（7.3）
        var mismatched = await VersionAsync(a.S.Physician, a.RecordId, otherVersion);
        Assert.Equal(HttpStatusCode.NotFound, mismatched.StatusCode);
        Assert.DoesNotContain("同じ患者の別の記録", await mismatched.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task REQ704_opening_the_version_list_and_a_version_is_recorded_as_a_patient_view()
    {
        var f = await OneFinalizedAsync();
        var (nurse, _) = await LoginStaffAsync(f.S.Tenant, "test-user-21", "架空 看護師一", Role.Nurse);
        var before = await CountViewsAsync(f.S.Tenant, f.PatientId);

        await VersionsOkAsync(nurse, f.RecordId);
        Assert.True(await CountViewsAsync(f.S.Tenant, f.PatientId) > before, "版の一覧の閲覧が記録に残っていない");
        var afterList = await CountViewsAsync(f.S.Tenant, f.PatientId);
        Assert.Equal(HttpStatusCode.OK, (await VersionAsync(nurse, f.RecordId, f.VersionId)).StatusCode);
        Assert.True(await CountViewsAsync(f.S.Tenant, f.PatientId) > afterList, "版の中身の閲覧が記録に残っていない");
    }

    private async Task<long> CountViewsAsync(Zero.Api.Tests.Auth.TestTenant tenant, string patientId) =>
        await CountAuditAsync(tenant, "patient.viewed", patientId) + await CountAuditAsync(tenant, "patient.viewed_without_appointment", patientId);

    // ---------- 過去の記録の一覧（7.4。#424 の引き継ぎ） ----------

    [Fact]
    [Trait("Req", "REQ-323-2")]
    [Trait("Req", "REQ-302-3")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_2_a_voided_record_is_hidden_from_the_history_by_default_and_shown_with_the_voiding_when_asked()
    {
        var s = await SetUpReceptionAsync();
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e, voided, voidedVersion) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1の診察：取消する");
        var (_, kept, _) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1'の本当の記録", s.Diabetes);
        await VoidOkAsync(s.Physician, voided, p1b.Id, e, voidedVersion, "架空の理由：取り違え");

        // 既定では出ない（取消した P1 の内容を、P1' の記録として出さない）
        var byDefault = await HistoryAsync(s.Physician, p1b.Id);
        Assert.Equal(HttpStatusCode.OK, byDefault.StatusCode);
        var defaultRaw = await byDefault.Content.ReadAsStringAsync(Ct);
        Assert.Equal([kept], JsonNode.Parse(defaultRaw)!["records"]!.AsArray().Select(r => (string)r!["recordId"]!).ToArray());
        Assert.DoesNotContain("P1の診察", defaultRaw, StringComparison.Ordinal);

        // 「取消を表示」：印・職員・日時・理由とともに出る
        var withVoided = await HistoryOkAsync(s.Physician, p1b.Id, "?includeVoided=true");
        var rows = withVoided["records"]!.AsArray();
        Assert.Equal(2, rows.Count);
        var voidedRow = rows.Single(r => (string)r!["recordId"]! == voided)!;
        Assert.Equal("架空の理由：取り違え", (string)voidedRow["voiding"]!["reason"]!);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string)voidedRow["voiding"]!["voidedBy"]!["staffId"]!);
        Assert.NotNull(voidedRow["voiding"]!["voidedAt"]);
        Assert.Null(rows.Single(r => (string)r!["recordId"]! == kept)!["voiding"]);
    }

    [Fact]
    [Trait("Req", "REQ-302-3")]
    [Trait("Hazard", "HZ-103")]
    public async Task HZ103_REQ302_3_the_history_row_of_a_corrected_record_is_the_latest_version_with_its_number()
    {
        var f = await OneFinalizedAsync("版1の訴え");
        var v2 = await CorrectOkAsync(f.S.Physician, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "架空の理由", "版2の訴え");

        var rows = (await HistoryOkAsync(f.S.Physician, f.PatientId))["records"]!.AsArray();

        var row = Assert.Single(rows)!; // 1つの記録は1行（古い版は版の一覧から開く）
        Assert.Equal(v2, (string)row["versionId"]!);
        Assert.Equal(2, (int)row["versionNumber"]!); // 画面は2以上で「訂正あり（第N版）」を出す（7.4）
        Assert.Equal("版2の訴え", (string)row["subjective"]!);
    }

    [Fact]
    [Trait("Req", "REQ-323-4")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_REQ323_4_the_history_of_p1_shows_the_rewrite_source_record_but_not_the_other_patient()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var (e1b, wrong, wrongVersion) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1の診察");
        await VoidOkAsync(s.Physician, wrong, p1b.Id, e1b, wrongVersion);
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var (rewritten, revision) = await RewriteOkAsync(s.Physician, e1, p1.Id, wrong);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, rewritten, p1.Id, e1, revision)).StatusCode);

        var response = await HistoryAsync(s.Physician, p1.Id);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        var row = Assert.Single(JsonNode.Parse(raw)!["records"]!.AsArray())!;

        Assert.Equal(rewritten, (string)row["recordId"]!);
        Assert.Equal(wrong, (string)row["rewriteOf"]!["recordId"]!);
        Assert.DoesNotContain(p1b.Id, raw, StringComparison.Ordinal); // 写した元の患者のIDは返さない（7.4）
        Assert.DoesNotContain(e1b, raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-302-3")]
    [Trait("Hazard", "HZ-105")]
    public async Task HZ105_REQ302_a_discarded_draft_never_appears_in_the_history_even_with_voided_records()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.Id);
        revision = await SaveOkAsync(s.Physician, recordId, p.Id, e, revision, "破棄した下書き");
        await DiscardOkAsync(s.Physician, recordId, p.Id, e, 1, 1, revision);

        foreach (var query in new[] { "", "?includeVoided=true" })
        {
            var raw = await (await HistoryAsync(s.Physician, p.Id, query)).Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(recordId, raw, StringComparison.Ordinal);
            Assert.DoesNotContain("破棄した下書き", raw, StringComparison.Ordinal);
        }
    }

    [Theory]
    [Trait("Req", "REQ-323-2")]
    [InlineData("?includeVoided=yes")]
    [InlineData("?includeVoided=1x")]
    public async Task REQ323_2_an_invalid_include_voided_value_is_400(string query)
    {
        var f = await OneFinalizedAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await HistoryAsync(f.S.Physician, f.PatientId, query)).StatusCode);
    }
}
