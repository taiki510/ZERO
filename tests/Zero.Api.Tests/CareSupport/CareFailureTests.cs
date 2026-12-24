using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 継続管理の失敗の場合（設計メモ 8.3・8.5、6.5。権限がない、入力が不正、別の患者・別の医療機関、二重に送った、同時に操作した）。
/// 実装より先に qa が書いた受入試験。実装の PR で Status=Pending を外す。
/// 拒まれた書き込みは、継続管理の表に何も増やさない（TablesRowCountAsync の前後比較）。
/// </summary>
[Trait("Issue", "273")]
public sealed class CareFailureTests : CareTestBase
{
    // ---- 権限（8.3。REQ-701） ----

    [Fact]
    public async Task AUTH_admin_and_unauthenticated_cannot_use_care_api_and_writes_are_not_recorded()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var before = await TablesRowCountAsync(c);
        // 管理者は患者情報を扱わない（本体と同じ）
        var admin = await As(c.Admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync($"{Care}/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync($"{Care}/extraction-runs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AssignAsync(c, taskId, "P-0002", c.NurseA, c.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ContactAsync(c, taskId, "P-0002", c.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CloseAsync(c, taskId, "P-0002", c.Admin)).StatusCode);
        // ログインしていない要求
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Care}/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"{Care}/extraction-runs")).StatusCode);
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
    }

    [Fact]
    public async Task AUTH_clerk_can_handle_tasks_but_cannot_manage_enrollments()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        var enrollBefore = await Count("SELECT count(*) FROM care.enrollment WHERE tenant_id=@t", ("t", c.Tenant.Id));
        await PutSourceAsync(c, PatientResource("pt-9", "P-0009"));
        var denied = await EnrollAsync(c, "P-0009", by: c.Clerk);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(enrollBefore, await Count("SELECT count(*) FROM care.enrollment WHERE tenant_id=@t", ("t", c.Tenant.Id)));
        // 事務の職員は、作業の一覧と抽出は使える（8.3）
        Assert.Equal(HttpStatusCode.OK, (await ExtractAsync(c, c.Clerk)).StatusCode);
        // 台帳に登録できるのは医師・看護師だけ（管理栄養士は不可）
        Assert.Equal(HttpStatusCode.Forbidden, (await EnrollAsync(c, "P-0009", by: c.Dietitian)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await EnrollAsync(c, "P-0009", by: c.Physician)).StatusCode);
    }

    [Fact]
    public async Task AUTH_dev_source_endpoint_requires_login_and_enrollment_manage_and_ignores_no_tenant_in_body()
    {
        var c = await SetUpCareAsync();
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(DevBundles, BundleOf(PatientResource("pt-9", "P-0009")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await As(c.Dietitian)).PostAsync(DevBundles, BundleOf(PatientResource("pt-9", "P-0009")))).StatusCode);
        // 本文に医療機関の欄があれば、黙って無視せず 400（9.1）
        var body = BundleOf(PatientResource("pt-9", "P-0009"));
        body["tenantCode"] = "kakuu-02";
        Assert.Equal(HttpStatusCode.BadRequest, (await (await As(c.NurseA)).PostAsync(DevBundles, body)).StatusCode);
    }

    // ---- 別の医療機関（ADR-0004・0015。8.5） ----

    [Fact]
    public async Task TENANT_other_tenant_task_id_gets_404_for_every_read_and_write_and_changes_nothing()
    {
        var a = await SetUpCareAsync(TenantCode1, "架空第一クリニック", "a");
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        var taskId = await OpenCase02TaskAsync(a);
        var before = await TablesRowCountAsync(a);
        var versionBefore = await TaskVersionAsync(a, taskId);
        var browser = await As(b.NurseA);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Care}/tasks/{taskId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"{Care}/tasks/{taskId}/fhir")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AssignAsync(b, taskId, "P-0002", b.NurseA, b.NurseA, expectedVersion: versionBefore)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ContactAsync(b, taskId, "P-0002", b.NurseA)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CloseAsync(b, taskId, "P-0002", b.NurseA, expectedVersion: versionBefore)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CancelTaskAsync(b, taskId, "P-0002", b.NurseA, expectedVersion: versionBefore)).StatusCode);
        Assert.Equal(before, await TablesRowCountAsync(a));
        Assert.Equal(versionBefore, await TaskVersionAsync(a, taskId));
        Assert.Equal("open", await TaskStatusAsync(a, taskId));
        // 「本当にないとき」と同じ応答（存在を漏らさない）：IDを除けば本文が同じ
        var missingId = Guid.NewGuid();
        var missing = await browser.GetAsync($"{Care}/tasks/{missingId}");
        var other = await browser.GetAsync($"{Care}/tasks/{taskId}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(
            (await missing.Content.ReadAsStringAsync(Ct)).Replace(missingId.ToString(), "<id>", StringComparison.OrdinalIgnoreCase),
            (await other.Content.ReadAsStringAsync(Ct)).Replace(taskId.ToString(), "<id>", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TENANT_other_tenant_staff_cannot_be_an_assignee_and_lists_do_not_leak()
    {
        var a = await SetUpCareAsync(TenantCode1, "架空第一クリニック", "a");
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        var taskId = await OpenCase02TaskAsync(a);
        var invalid = await AssignAsync(a, taskId, "P-0002", to: b.NurseA, by: a.NurseA);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.EndsWith("invalid-assignee", await ProblemCodeAsync(invalid), StringComparison.Ordinal);
        Assert.False(ListHasTask(await ListTasksAsync(b, b.NurseA), taskId));
        Assert.Equal(0, await Count("SELECT count(*) FROM care.task_assignment WHERE tenant_id=@t AND to_staff_id=@s", ("t", a.Tenant.Id), ("s", b.NurseA.StaffId)));
    }

    [Fact]
    public async Task TENANT_task_rows_cannot_be_read_by_the_app_role_without_tenant_context()
    {
        var a = await SetUpCareAsync(TenantCode1, "架空第一クリニック", "a");
        await OpenCase02TaskAsync(a);
        await using var connection = await new TenantIsolation.IsolationDb(Root).OpenAppAsync();
        foreach (var table in new[] { "care.task", "care.task_trigger", "care.task_assignment", "care.contact_attempt", "care.enrollment", "care.extraction_run" })
        {
            var count = await TenantIsolation.IsolationDb.ScalarAsync(connection, $"SELECT count(*) FROM {table}");
            Assert.Equal(0L, count);
        }
    }

    // ---- 患者の取り違え（6.5。CASE-02-S2、HZ-001） ----

    [Fact]
    public async Task HZ001_every_write_with_another_patients_key_is_rejected_with_patient_mismatch_and_writes_nothing()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await EnrollOkAsync(c, "P-0003"); // P2'（同じ読みの別の患者）
        var before = await TablesRowCountAsync(c);
        var version = await TaskVersionAsync(c, taskId);
        var responses = new[]
        {
            await AssignAsync(c, taskId, "P-0003", c.NurseA, c.NurseA, version),
            await ContactAsync(c, taskId, "P-0003", c.NurseA),
            await CloseAsync(c, taskId, "P-0003", c.NurseA, expectedVersion: version),
            await CancelTaskAsync(c, taskId, "P-0003", c.NurseA, expectedVersion: version),
        };
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.EndsWith("patient-mismatch", await ProblemCodeAsync(response), StringComparison.Ordinal);
        }
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal(version, await TaskVersionAsync(c, taskId));
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        // 台帳の主担当・終了も同じ
        var enrollmentId = (Guid)(await Db("SELECT id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0002'", ("t", c.Tenant.Id)))!;
        var end = await (await As(c.NurseA)).PostAsync($"{Care}/enrollments/{enrollmentId}/end", new JsonObject
        {
            ["patientKey"] = Key("P-0003"), ["expectedVersion"] = 1, ["reason"] = "other", ["note"] = "試験",
        });
        Assert.Equal(HttpStatusCode.Conflict, end.StatusCode);
        Assert.EndsWith("patient-mismatch", await ProblemCodeAsync(end), StringComparison.Ordinal);
        Assert.Equal("active", await Db("SELECT status FROM care.enrollment WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", enrollmentId)));
        // 拒んだことは監査に残る（6.5）。氏名・電話番号・メモの本文は載らない（8.4）
        Assert.True(await Count("SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t", ("t", c.Tenant.Id)) > 0);
    }

    [Fact]
    public async Task HZ001_matching_patient_key_in_body_but_task_of_another_patient_in_url_is_rejected()
    {
        var c = await SetUpCareAsync();
        var taskP2 = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, PatientResource("pt-3", "P-0003"), EncounterResource("enc-3-0", "pt-3", "finished", Today().AddDays(-50)));
        await EnrollOkAsync(c, "P-0003");
        await ExtractOkAsync(c);
        var taskP3 = await OpenTaskIdAsync(c, "P-0003");
        var before = await TablesRowCountAsync(c);
        // P3 の鍵で、P2 の作業に連絡を書く
        var response = await ContactAsync(c, taskP2, "P-0003", c.NurseA);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.NotEqual(taskP2, taskP3);
        Assert.Equal(0, await Count("SELECT count(*) FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskP3)));
    }

    [Fact]
    public async Task HZ001_enrollment_with_a_birth_date_that_differs_from_the_source_patient_is_rejected_and_writes_nothing()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002", birth: "1975-06-15"));
        var before = await TablesRowCountAsync(c);
        var response = await EnrollAsync(c, "P-0002", birth: "1980-01-01");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.EndsWith("patient-confirmation-mismatch", await ProblemCodeAsync(response), StringComparison.Ordinal);
        Assert.Equal(before, await TablesRowCountAsync(c));
    }

    [Fact]
    public async Task HZ001_enrollment_of_inactive_deceased_ambiguous_or_missing_source_patient_is_rejected()
    {
        var c = await SetUpCareAsync();
        // #557 から、登録には同じ患者の使える確かめが要る。使えない患者からは確かめの ID が出ない（Issue557 の EN-1）ので、
        // 4人とも使えるうちに確かめ、確かめた後に連携元が変わった形にする（登録の手順が連携元を読み直して拒むことを見る）
        await PutSourceAsync(c, PatientResource("pt-a", "P-0101"), PatientResource("pt-d", "P-0102"), PatientResource("pt-x1", "P-0103"), PatientResource("pt-m", "P-9999"));
        var bodies = new List<JsonObject>();
        foreach (var number in new[] { "P-0101", "P-0102", "P-0103", "P-9999" }) bodies.Add(await EnrollBodyAsync(await As(c.NurseA), number));
        await PutSourceAsync(c, PatientResource("pt-a", "P-0101", active: false), PatientResource("pt-d", "P-0102", deceased: true),
            PatientResource("pt-x2", "P-0103"), PatientResource("pt-m", "P-9998"));
        var before = await TablesRowCountAsync(c);
        // 設計メモ 6.5：鍵の患者がちょうど1人いて、active で死亡でなく、生年月日が一致するときだけ登録を作り、そうでなければ
        // 409 patient-confirmation-mismatch で何も書かない（8.5 にこの場合の別の符号はないので、同じ符号と読んだ）
        foreach (var body in bodies)
        {
            var response = await EnrollmentSteps.SendEnrollAsync(await As(c.NurseA), body);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.EndsWith("patient-confirmation-mismatch", await ProblemCodeAsync(response), StringComparison.Ordinal);
        }
        Assert.Equal(before, await TablesRowCountAsync(c));
    }

    [Fact]
    public async Task HZ001_enrollment_with_a_key_system_that_differs_from_the_configured_system_is_rejected()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"));
        var before = await TablesRowCountAsync(c);
        var response = await (await As(c.NurseA)).PostAsync($"{Care}/enrollments", new JsonObject
        {
            ["patientKey"] = Key("P-0002", "https://example.invalid/fhir/sid/other-system"),
            ["lookupId"] = EnrollmentSteps.IdOf(await EnrollmentSteps.UsableLookupAsync(await As(c.NurseA), Key("P-0002"))).ToString(), // 正しい番号の種類での確かめ
            ["confirmedName"] = null,
            ["confirmedKana"] = null,
            ["confirmedBirthDate"] = "1975-06-15",
            ["confirmedGender"] = null,
            ["program"] = "diabetes",
        });
        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(before, await TablesRowCountAsync(c));
    }

    [Fact]
    public async Task AC_enrollment_twice_for_the_same_patient_is_rejected_with_already_enrolled()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        var response = await EnrollAsync(c, "P-0002");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.EndsWith("already-enrolled", await ProblemCodeAsync(response), StringComparison.Ordinal);
        Assert.Equal(1, await Count("SELECT count(*) FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0002' AND status='active'", ("t", c.Tenant.Id)));
    }

    /// <summary>
    /// 登録の前の確かめは、#308 の設計（fhir-read-api.md 3.6・8.2・9節、#326 の対策1）で、確かめの記録の表 care.source_patient_lookup に1行を書くようになった。
    /// 業務の表（台帳・作業・きっかけ・割当・連絡）には書かないこと、台帳の検索は何も書かないこと、偽造リクエスト対策の札なしでは何も書かないことは、これまでどおり確かめる。
    /// </summary>
    [Fact]
    public async Task AC_lookup_writes_only_one_lookup_record_and_search_writes_nothing_to_care_tables_and_both_need_the_antiforgery_token()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002"));
        var before = await TablesRowCountAsync(c);
        var browser = await As(c.NurseA);
        var lookup = await browser.PostAsync($"{Care}/source-patients/lookup", new JsonObject { ["patientKey"] = Key("P-0002") });
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.Equal(1, await LookupRowCountAsync(c));
        var search = await browser.PostAsync($"{Care}/enrollments/search", new JsonObject { ["patientKey"] = Key("P-0002") });
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal(1, await LookupRowCountAsync(c)); // 台帳の検索は確かめの記録を書かない
        // 偽造リクエスト対策の札なしは 400（patients.md 9.2 と同じ）
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendAsync(HttpMethod.Post, $"{Care}/source-patients/lookup", new JsonObject { ["patientKey"] = Key("P-0002") }, withAntiforgery: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendAsync(HttpMethod.Post, $"{Care}/enrollments/search", new JsonObject { ["patientKey"] = Key("P-0002") }, withAntiforgery: false)).StatusCode);
        // 書き込みの口も、札なしでは書かない
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.SendAsync(HttpMethod.Post, $"{Care}/extraction-runs", new { }, withAntiforgery: false)).StatusCode);
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal(1, await LookupRowCountAsync(c));
    }

    private Task<long> LookupRowCountAsync(Ctx c) => Count("SELECT count(*) FROM care.source_patient_lookup WHERE tenant_id=@t", ("t", c.Tenant.Id));

    [Fact]
    public async Task AC_care_source_not_configured_tenant_gets_409_and_nothing_is_extracted()
    {
        var c = await SetUpCareAsync(UnconfiguredTenantCode, "架空第三クリニック", "c");
        var response = await ExtractAsync(c);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.EndsWith("care-source-not-configured", await ProblemCodeAsync(response), StringComparison.Ordinal);
        Assert.Equal(0, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t AND outcome='completed'", ("t", c.Tenant.Id)));
    }

    // ---- 二重に送った・同時に操作した（8.2・8.5） ----

    [Fact]
    public async Task IDEMPOTENCY_resending_the_same_contact_returns_the_same_result_without_a_second_row()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var requestId = Guid.NewGuid();
        var attemptedAt = Clock.GetUtcNow().AddMinutes(-10);
        var first = await ContactAsync(c, taskId, "P-0002", c.NurseA, clientRequestId: requestId, attemptedAt: attemptedAt);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var second = await ContactAsync(c, taskId, "P-0002", c.NurseA, clientRequestId: requestId, attemptedAt: attemptedAt);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, await Count("SELECT count(*) FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
    }

    [Fact]
    public async Task IDEMPOTENCY_same_client_request_id_with_another_task_patient_or_content_is_rejected_and_nothing_is_added()
    {
        var c = await SetUpCareAsync();
        var taskP2 = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, PatientResource("pt-3", "P-0003"), EncounterResource("enc-3-0", "pt-3", "finished", Today().AddDays(-50)));
        await EnrollOkAsync(c, "P-0003");
        await ExtractOkAsync(c);
        var taskP3 = await OpenTaskIdAsync(c, "P-0003");
        var requestId = Guid.NewGuid();
        var attemptedAt = Clock.GetUtcNow().AddMinutes(-10);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskP2, "P-0002", c.NurseA, clientRequestId: requestId, attemptedAt: attemptedAt)).StatusCode);
        var before = await TablesRowCountAsync(c);
        // 患者Bの作業に、患者Aで使った ID を使う
        var otherPatient = await ContactAsync(c, taskP3, "P-0003", c.NurseA, clientRequestId: requestId, attemptedAt: attemptedAt);
        Assert.Equal(HttpStatusCode.Conflict, otherPatient.StatusCode);
        Assert.EndsWith("client-request-id-reused", await ProblemCodeAsync(otherPatient), StringComparison.Ordinal);
        Assert.DoesNotContain("P-0002", await otherPatient.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 別の患者の記録を返さない
        // 同じ作業でも中身が違えば拒む
        var differentContent = await ContactAsync(c, taskP2, "P-0002", c.NurseA, result: "reached", clientRequestId: requestId, attemptedAt: attemptedAt);
        Assert.Equal(HttpStatusCode.Conflict, differentContent.StatusCode);
        Assert.Equal(before, await TablesRowCountAsync(c));
    }

    [Fact]
    public async Task CONCURRENCY_two_nurses_handing_off_with_the_same_version_one_succeeds_and_the_other_gets_version_conflict()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var version = await TaskVersionAsync(c, taskId);
        var results = await Task.WhenAll(
            AssignAsync(c, taskId, "P-0002", c.NurseA, c.NurseA, version),
            AssignAsync(c, taskId, "P-0002", c.NurseB, c.NurseB, version));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        var loser = results.Single(r => r.StatusCode != HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        Assert.EndsWith("version-conflict", await ProblemCodeAsync(loser), StringComparison.Ordinal);
        Assert.Equal(1, await Count("SELECT count(*) FROM care.task_assignment WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task CONCURRENCY_close_and_handoff_at_the_same_time_leave_a_consistent_task()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c, c.NurseA.StaffId);
        var version = await TaskVersionAsync(c, taskId);
        var results = await Task.WhenAll(
            CloseAsync(c, taskId, "P-0002", c.NurseA, "other", expectedVersion: version),
            AssignAsync(c, taskId, "P-0002", c.NurseB, c.NurseA, version));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.DoesNotContain(results, r => (int)r.StatusCode >= 500);
        var status = await TaskStatusAsync(c, taskId);
        var last = (Guid?)await Db("SELECT to_staff_id FROM care.task_assignment WHERE tenant_id=@t AND task_id=@i ORDER BY changed_at DESC, id DESC LIMIT 1", ("t", c.Tenant.Id), ("i", taskId));
        Assert.Equal(last, (Guid?)await Db("SELECT assignee_staff_id FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId))); // 担当の列と最後の割当が食い違わない
        Assert.True(status is "done" or "open");
    }

    [Fact]
    public async Task CONCURRENCY_two_simultaneous_extractions_do_not_duplicate_tasks_and_the_loser_gets_409()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        AdvanceDays(21);
        await PutSourceAsync(c, AppointmentResource("ap-2-28", "pt-2", "cancelled", Today().AddDays(7), cancelReason: "患者の都合"));
        AdvanceDays(21);
        var results = await Task.WhenAll(ExtractAsync(c, c.NurseA), ExtractAsync(c, c.NurseB));
        Assert.DoesNotContain(results, r => (int)r.StatusCode >= 500);
        Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict));
        Assert.Equal(1, await TaskCountAsync(c, "P-0002"));
        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task CONCURRENCY_extraction_between_reading_and_writing_does_not_make_a_stale_version_fail()
    {
        // 抽出は last_match_state を書き換えるが version は上げない（6.6）
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var version = await TaskVersionAsync(c, taskId);
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(version, await TaskVersionAsync(c, taskId));
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", c.NurseB, c.NurseA, version)).StatusCode);
    }

    // ---- 閉じた作業・入力の誤り ----

    [Fact]
    public async Task STATE_closed_task_rejects_every_write_except_retraction_and_stays_closed()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "reached")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "other")).StatusCode);
        var version = await TaskVersionAsync(c, taskId);
        var before = await TablesRowCountAsync(c);
        var responses = new[]
        {
            await ContactAsync(c, taskId, "P-0002", c.NurseA),
            await AssignAsync(c, taskId, "P-0002", c.NurseB, c.NurseA, version),
            await CloseAsync(c, taskId, "P-0002", c.NurseA, "other", expectedVersion: version),
            await CancelTaskAsync(c, taskId, "P-0002", c.NurseA, expectedVersion: version),
        };
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.EndsWith("task-closed", await ProblemCodeAsync(response), StringComparison.Ordinal);
        }
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal("done", await TaskStatusAsync(c, taskId));
        Assert.Equal(version, await TaskVersionAsync(c, taskId));
    }

    [Fact]
    public async Task INPUT_contact_in_the_future_and_assignee_without_permission_are_rejected_with_nothing_written()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var before = await TablesRowCountAsync(c);
        var future = await ContactAsync(c, taskId, "P-0002", c.NurseA, attemptedAt: Clock.GetUtcNow().AddDays(1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, future.StatusCode);
        Assert.EndsWith("attempted-at-in-future", await ProblemCodeAsync(future), StringComparison.Ordinal);
        var adminAssignee = await AssignAsync(c, taskId, "P-0002", c.Admin, c.NurseA); // 管理者は作業を扱う操作を持たない
        Assert.Equal(HttpStatusCode.UnprocessableEntity, adminAssignee.StatusCode);
        Assert.EndsWith("invalid-assignee", await ProblemCodeAsync(adminAssignee), StringComparison.Ordinal);
        Assert.Equal(before, await TablesRowCountAsync(c));
    }

    [Fact]
    public async Task INPUT_close_as_appointment_booked_needs_a_valid_future_booked_appointment_of_the_same_patient()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var d = Today();
        await PutSourceAsync(c,
            AppointmentResource("ap-old", "pt-2", "booked", d.AddDays(-1)),
            AppointmentResource("ap-cancelled", "pt-2", "cancelled", d.AddDays(7)));
        var before = await TablesRowCountAsync(c);
        var missingRef = await CloseAsync(c, taskId, "P-0002", c.NurseA, "appointment_booked", appointmentRef: null);
        Assert.True((int)missingRef.StatusCode is >= 400 and < 500);
        var past = await CloseAsync(c, taskId, "P-0002", c.NurseA, "appointment_booked", appointmentRef: "APPT-ap-old");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, past.StatusCode);
        Assert.EndsWith("appointment-not-bookable", await ProblemCodeAsync(past), StringComparison.Ordinal);
        var cancelled = await CloseAsync(c, taskId, "P-0002", c.NurseA, "appointment_booked", appointmentRef: "APPT-ap-cancelled");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cancelled.StatusCode);
        var unknown = await CloseAsync(c, taskId, "P-0002", c.NurseA, "appointment_booked", appointmentRef: "APPT-does-not-exist");
        Assert.False(unknown.IsSuccessStatusCode);
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
    }

    [Fact]
    public async Task INPUT_retraction_rules_other_task_404_retraction_of_retraction_422_twice_409_empty_reason_rejected()
    {
        var c = await SetUpCareAsync();
        var taskP2 = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, PatientResource("pt-3", "P-0003"), EncounterResource("enc-3-0", "pt-3", "finished", Today().AddDays(-50)));
        await EnrollOkAsync(c, "P-0003");
        await ExtractOkAsync(c);
        var taskP3 = await OpenTaskIdAsync(c, "P-0003");
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskP3, "P-0003", c.NurseA)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskP2, "P-0002", c.NurseA)).StatusCode);
        var attemptP3 = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskP3)))!;
        var attemptP2 = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i", ("t", c.Tenant.Id), ("i", taskP2)))!;
        var browser = await As(c.NurseA);
        static JsonObject Body(string reason) => new() { ["patientKey"] = Key("P-0002"), ["clientRequestId"] = Guid.NewGuid().ToString(), ["reason"] = reason };
        var before = await TablesRowCountAsync(c);
        // 別の作業（別の患者）の試みを、URL の作業と本文の鍵が合っていても指せない
        Assert.Equal(HttpStatusCode.NotFound, (await browser.PostAsync($"{Care}/tasks/{taskP2}/contacts/{attemptP3}/retraction", Body("誤記"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.PostAsync($"{Care}/tasks/{taskP2}/contacts/{Guid.NewGuid()}/retraction", Body("誤記"))).StatusCode);
        // 理由が空・空白だけは拒む
        Assert.True((int)(await browser.PostAsync($"{Care}/tasks/{taskP2}/contacts/{attemptP2}/retraction", Body("   "))).StatusCode is >= 400 and < 500);
        Assert.Equal(before, await TablesRowCountAsync(c));
        // 付ける
        Assert.Equal(HttpStatusCode.Created, (await browser.PostAsync($"{Care}/tasks/{taskP2}/contacts/{attemptP2}/retraction", Body("別の患者に電話した"))).StatusCode);
        // 2度目は 409
        var twice = await browser.PostAsync($"{Care}/tasks/{taskP2}/contacts/{attemptP2}/retraction", Body("もう一度"));
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.EndsWith("already-retracted", await ProblemCodeAsync(twice), StringComparison.Ordinal);
        // 印の行への印は 422
        var retractionId = (Guid)(await Db("SELECT id FROM care.contact_attempt WHERE tenant_id=@t AND task_id=@i AND entry_kind='retraction'", ("t", c.Tenant.Id), ("i", taskP2)))!;
        var onRetraction = await browser.PostAsync($"{Care}/tasks/{taskP2}/contacts/{retractionId}/retraction", Body("印の誤記"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, onRetraction.StatusCode);
        Assert.EndsWith("not-an-attempt", await ProblemCodeAsync(onRetraction), StringComparison.Ordinal);
    }

    [Fact]
    public async Task INPUT_unknown_task_kind_code_and_malformed_bodies_are_rejected_at_the_boundary()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var before = await TablesRowCountAsync(c);
        var browser = await As(c.NurseA);
        // 本文に患者の鍵がない・形が違う・列挙にない値
        Assert.True((int)(await browser.PostAsync($"{Care}/tasks/{taskId}/contacts", new JsonObject { ["clientRequestId"] = Guid.NewGuid().ToString() })).StatusCode is >= 400 and < 500);
        Assert.True((int)(await browser.PostAsync($"{Care}/tasks/{taskId}/assignment", new JsonObject { ["patientKey"] = Key("P-0002"), ["expectedVersion"] = 1, ["toStaffId"] = "not-a-guid" })).StatusCode is >= 400 and < 500);
        Assert.True((int)(await ContactAsync(c, taskId, "P-0002", c.NurseA, result: "bogus")).StatusCode is >= 400 and < 500);
        Assert.True((int)(await CloseAsync(c, taskId, "P-0002", c.NurseA, outcome: "bogus")).StatusCode is >= 400 and < 500);
        // 患者番号に FHIR の検索で意味を持つ文字（10節の未決の入力検証）
        var injection = await browser.PostAsync($"{Care}/source-patients/lookup", new JsonObject { ["patientKey"] = Key("P-0002,P-0003|x$y\\z") });
        Assert.True((int)injection.StatusCode is >= 400 and < 500);
        Assert.Equal(before, await TablesRowCountAsync(c));
    }

    // ---- ログと URL に患者の情報を出さない（8.1 の注、8.4。NFR-004、REQ-203 の5） ----

    [Fact]
    public async Task PRIVACY_patient_number_name_and_phone_never_appear_in_logs_or_audit_records_of_care_operations()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var browser = await As(c.NurseA);
        _ = await browser.PostAsync($"{Care}/source-patients/lookup", new JsonObject { ["patientKey"] = Key("P-0002") });
        _ = await browser.PostAsync($"{Care}/enrollments/search", new JsonObject { ["patientKey"] = Key("P-0002") });
        _ = await browser.GetAsync($"{Care}/tasks/{taskId}");
        _ = await ContactAsync(c, taskId, "P-0002", c.NurseA, note: "秘密のメモ本文テスト");
        var logs = string.Join("\n", Logs.Lines);
        Assert.DoesNotContain("P-0002", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("架空　患者S02", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("000-0000-0002", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("秘密のメモ本文テスト", logs, StringComparison.Ordinal);
        var audit = await Db("SELECT string_agg(row_to_json(a)::text, ' ') FROM audit.audit_entry a WHERE tenant_id=@t", ("t", c.Tenant.Id)) as string ?? "";
        Assert.DoesNotContain("P-0002", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("架空　患者S02", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("000-0000-0002", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("秘密のメモ本文テスト", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AUDIT_each_care_write_leaves_an_audit_record_with_the_operation_kind()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", c.NurseA, c.NurseA)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", c.NurseB, c.NurseA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseB)).StatusCode);
        foreach (var action in new[] { "care.enrollment_created", "care.extraction_run", "care.task_assigned", "care.contact_recorded", "care.task_handed_off", "care.task_closed" })
            Assert.True(await Count("SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t AND action=@a", ("t", c.Tenant.Id), ("a", action)) >= 1, $"監査に {action} がない");
    }
}
