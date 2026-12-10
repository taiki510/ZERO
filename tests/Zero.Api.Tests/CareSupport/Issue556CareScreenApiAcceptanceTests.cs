using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 継続管理の画面（#556 M5-02、リスクA）が API に足すもの（設計メモ docs/specs/care-followup.md 12.11・12.14 の12）の受入試験。
/// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。実装の PR で Status=Pending を外す。
/// 画面の試験は web/src/care/care.test.tsx。
///
/// 設計メモが形を決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。ここだけを直せば済むように定数にまとめた）：
/// H1 担当の候補の応答：配列は items（なければ応答の根が配列）。行は staffId・displayName・roles（職種の名前。文字列か配列）。
/// H2 409 version-conflict の変更者：本文の lastChange に { displayName, changedAt, isCurrentUser }。
/// H3 台帳の終了（誤りの返し方）：endEnrollment を outcome=transferred 以外で送ったときは 400（12.11 の6）。
/// H4 PM の申し送り（利用者IDを返さない）：担当の候補は、ログインに使う利用者ID（TestUser.UserId）を応答のどこにも載せない。代わりの値の名前は決めない。
/// H5 PM の申し送り（unreadableReason は決まった値）：値は ReadableReasons のどれか（12.11 の8の例と、実装にある identity-mismatch・identity-unconfirmed など）。
/// 12.11 の6 の「enrollment」は { enrollmentId, version, status, primaryStaff }（status は active／ended）。
/// </summary>
[Trait("Issue", "556")]
[Trait("Status", "Pending")]
public sealed class Issue556CareScreenApiAcceptanceTests : CareTestBase
{
    private const string LastChangeField = "lastChange";

    private static readonly string[] ReadableReasons =
        ["source-unavailable", "not-found", "key-system-mismatch", "source-not-configured", "identity-mismatch", "identity-unconfirmed", "ambiguous", "inactive", "malformed"];

    private async Task<JsonNode> DetailAsync(Ctx c, Guid taskId, TestStaff? by = null)
    {
        var response = await (await As(by ?? c.NurseA)).GetAsync($"{Care}/tasks/{taskId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    private async Task<HttpResponseMessage> CloseWithEndAsync(Ctx c, Guid taskId, string number, TestStaff by, int? enrollmentVersion = null,
        string outcome = "transferred", int? taskVersion = null, string? note = "他院へ移った（試験）")
    {
        var detail = await DetailAsync(c, taskId);
        return await (await As(by)).PostAsync($"{Care}/tasks/{taskId}/close", new JsonObject
        {
            ["patientKey"] = Key(number),
            ["expectedVersion"] = taskVersion ?? (int)detail["version"]!,
            ["outcome"] = outcome,
            ["note"] = note,
            ["endEnrollment"] = new JsonObject { ["expectedVersion"] = enrollmentVersion ?? (int)detail["enrollment"]!["version"]! },
        });
    }

    private Task<long> EnrollmentEndedCountAsync(Ctx c) =>
        Count("SELECT count(*) FROM care.enrollment WHERE tenant_id=@t AND status='ended'", ("t", c.Tenant.Id));

    private Task<long> AuditCountAsync(Ctx c, string action) =>
        Count("SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t AND action=@a", ("t", c.Tenant.Id), ("a", action));

    // ---- 12.11 の1〜5：画面のために足す項目 ----

    [Fact]
    public async Task API1_conditions_return_the_source_kind_so_the_screen_can_show_open_in_main_only_when_the_source_is_the_main_system()
    {
        var c = await SetUpCareAsync();
        var response = await (await As(c.NurseA)).GetAsync($"{Care}/conditions");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("fixture", (string?)(await JsonOf(response))!["sourceKind"]);
    }

    [Fact]
    public async Task API2_task_detail_appointments_and_last_appointment_carry_the_start_date_time()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var detail = await DetailAsync(c, taskId);
        var appointment = detail["appointments"]!.AsArray().Single();
        Assert.Contains("T10:00", (string?)appointment!["start"] ?? "", StringComparison.Ordinal); // 日付だけでは同じ日の別の予約と見分けられない
        Assert.Contains("T10:00", (string?)detail["lastAppointment"]!["start"] ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task API3_task_detail_has_the_enrollment_with_version_status_and_primary_staff()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c, primaryStaff: null);
        var enrollment = (await DetailAsync(c, taskId))["enrollment"]!;
        var expected = (Guid)(await Db("SELECT id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0002'", ("t", c.Tenant.Id)))!;
        Assert.Equal(expected.ToString(), (string?)enrollment["enrollmentId"], ignoreCase: true);
        Assert.Equal("active", (string?)enrollment["status"]);
        Assert.NotNull(enrollment["version"]);
    }

    [Fact]
    public async Task API4_list_rows_say_whether_the_assignee_is_the_current_user_and_still_matching_rows_carry_the_patient_display()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", c.NurseA, c.NurseA)).StatusCode);
        var asA = (await ListTasksAsync(c, c.NurseA))[ItemsField]!.AsArray().Single(r => string.Equals((string?)r!["taskId"], taskId.ToString(), StringComparison.OrdinalIgnoreCase))!;
        var asB = (await ListTasksAsync(c, c.NurseB))[ItemsField]!.AsArray().Single(r => string.Equals((string?)r!["taskId"], taskId.ToString(), StringComparison.OrdinalIgnoreCase))!;
        Assert.True((bool?)asA["assignee"]!["isCurrentUser"]);
        Assert.False((bool?)asB["assignee"]!["isCurrentUser"]); // 同じ作業でも、読む職員で変わる

        // 閉じた後も条件に当たり続ける欄の行にも、一覧の行と同じ形の患者の表示（読めなければ患者IDだけ）が付く
        Assert.Equal(HttpStatusCode.OK, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "wrong_number")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "unreachable")).StatusCode);
        AdvanceDays(1);
        await ExtractOkAsync(c);
        var still = (await ListTasksAsync(c, c.NurseA))[StillMatchingField]!.AsArray().Single()!;
        Assert.True((bool?)still["patient"]!["readable"]);
        Assert.Equal("架空　患者S02", (string?)still["patient"]!["name"]);
        Assert.Equal("P-0002", (string?)still["patient"]!["patientKey"]!["value"]);
    }

    [Fact]
    public async Task API5_still_matching_row_for_an_unreadable_patient_has_only_the_patient_key_and_the_reason()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(HttpStatusCode.OK, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "wrong_number")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "unreachable")).StatusCode);
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = false })).IsSuccessStatusCode);
        var still = (await ListTasksAsync(c, c.NurseA))[StillMatchingField]!.AsArray().Single()!;
        Assert.False((bool?)still["patient"]!["readable"]);
        Assert.Equal("P-0002", (string?)still["patient"]!["patientKey"]!["value"]);
        Assert.DoesNotContain("架空", RawText(still), StringComparison.Ordinal); // 氏名を推し量って出さない
    }

    // ---- 12.11 の4：担当の候補（PM の申し送り：利用者IDを返さない） ----

    [Fact]
    public async Task STAFF1_candidates_are_the_staff_of_this_clinic_who_can_handle_tasks_and_never_include_login_ids_or_other_clinics()
    {
        var c = await SetUpCareAsync();
        var other = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        var response = await (await As(c.NurseA)).GetAsync($"{Care}/staff-candidates");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await JsonOf(response))!;
        var rows = (body is JsonArray root ? root : body["items"]!.AsArray());
        var ids = rows.Select(r => (string?)r!["staffId"]).ToList();
        Assert.Contains(c.NurseB.StaffId.ToString(), ids, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(c.Clerk.StaffId.ToString(), ids, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(c.Admin.StaffId.ToString(), ids, StringComparer.OrdinalIgnoreCase); // 管理者は作業を扱えない
        Assert.DoesNotContain(other.NurseA.StaffId.ToString(), ids, StringComparer.OrdinalIgnoreCase);
        var text = RawText(body);
        Assert.Contains("試験 看護師B", text, StringComparison.Ordinal);
        foreach (var staff in new[] { c.NurseA, c.NurseB, c.Clerk, c.Dietitian, c.Physician, c.Admin })
            Assert.DoesNotContain(staff.User.UserId, text, StringComparison.Ordinal); // ログインに使う値を載せない（H4）
        Assert.DoesNotContain("架空第二", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task STAFF2_candidates_need_the_task_handle_permission_and_a_login()
    {
        var c = await SetUpCareAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await (await As(c.Admin)).GetAsync($"{Care}/staff-candidates")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync($"{Care}/staff-candidates")).StatusCode);
    }

    // ---- 12.11 の3：409 version-conflict に誰が変えたか（12.14 の12(c)） ----

    [Fact]
    public async Task CONFLICT1_version_conflict_names_who_changed_it_to_a_reader_and_says_when_the_change_was_by_the_same_user()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var stale = await TaskVersionAsync(c, taskId);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", c.NurseB, c.NurseB, stale)).StatusCode);

        var byOther = await ContactOrAssign(c, taskId, c.NurseA, stale);
        Assert.Equal(HttpStatusCode.Conflict, byOther.StatusCode);
        Assert.EndsWith("version-conflict", await ProblemCodeAsync(byOther), StringComparison.Ordinal);
        var change = (await JsonOf(byOther))![LastChangeField]!;
        Assert.Equal("試験 看護師B", (string?)change["displayName"]);
        Assert.False((bool?)change["isCurrentUser"]);
        Assert.NotNull(change["changedAt"]);

        // 変えたのが自分（別のタブ）なら、そう分かる（「別の職員」と書かせない）
        var bySelf = await ContactOrAssign(c, taskId, c.NurseB, stale);
        Assert.Equal(HttpStatusCode.Conflict, bySelf.StatusCode);
        Assert.True((bool?)(await JsonOf(bySelf))![LastChangeField]!["isCurrentUser"]);
    }

    [Fact]
    public async Task CONFLICT2_the_changer_is_not_shown_to_someone_who_cannot_read_the_task_and_other_clinics_get_not_found_without_it()
    {
        var c = await SetUpCareAsync();
        var other = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        var taskId = await OpenCase02TaskAsync(c);
        var stale = await TaskVersionAsync(c, taskId);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", c.NurseB, c.NurseB, stale)).StatusCode);
        var admin = await ContactOrAssign(c, taskId, c.Admin, stale);
        Assert.Equal(HttpStatusCode.Forbidden, admin.StatusCode);
        Assert.DoesNotContain("試験 看護師B", await admin.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var foreign = await (await As(other.NurseA)).PostAsync($"{Care}/tasks/{taskId}/assignment", new JsonObject
        {
            ["patientKey"] = Key("P-0002"), ["expectedVersion"] = stale, ["toStaffId"] = other.NurseA.StaffId.ToString(),
        });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.DoesNotContain("試験 看護師B", await foreign.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> ContactOrAssign(Ctx c, Guid taskId, TestStaff by, int staleVersion) =>
        await (await As(by)).PostAsync($"{Care}/tasks/{taskId}/assignment", new JsonObject
        {
            ["patientKey"] = Key("P-0002"), ["expectedVersion"] = staleVersion, ["toStaffId"] = by.StaffId.ToString(),
        });

    // ---- 12.11 の6：閉じると同時に台帳も終える（他院へ移った） ----

    [Fact]
    public async Task END1_close_with_end_enrollment_closes_the_task_and_ends_the_enrollment_together_with_two_audit_records()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var response = await CloseWithEndAsync(c, taskId, "P-0002", c.NurseA);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("done", await TaskStatusAsync(c, taskId));
        Assert.Equal("transferred", await Db("SELECT outcome FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal("ended", await Db("SELECT status FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0002'", ("t", c.Tenant.Id)));
        Assert.Equal("transferred", await Db("SELECT end_reason FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0002'", ("t", c.Tenant.Id)));
        Assert.Equal("他院へ移った（試験）", await Db("SELECT end_note FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0002'", ("t", c.Tenant.Id)));
        Assert.Equal(1, await AuditCountAsync(c, "care.task_closed"));
        Assert.Equal(1, await AuditCountAsync(c, "care.enrollment_ended"));
        // 以後その患者を拾わない
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal(0, await OpenTaskCountAsync(c, "P-0002"));
    }

    [Fact]
    public async Task END2_end_enrollment_with_any_other_outcome_is_400_and_nothing_changes()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal(HttpStatusCode.OK, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "wrong_number")).StatusCode);
        var before = await TablesRowCountAsync(c);
        foreach (var outcome in new[] { "other", "unreachable", "declined", "appointment_booked" })
        {
            var response = await CloseWithEndAsync(c, taskId, "P-0002", c.NurseA, outcome: outcome);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(0, await EnrollmentEndedCountAsync(c));
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal(0, await AuditCountAsync(c, "care.task_closed"));
    }

    [Fact]
    public async Task END3_a_clerk_without_enrollment_manage_gets_403_before_any_conflict_and_nothing_or_audit_is_written()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        // 版が古くても、台帳を終える権限がなければ 403 が先（409 で他人の変更を教えない。12.14 の12(a)）
        var staleVersion = await TaskVersionAsync(c, taskId);
        Assert.Equal(HttpStatusCode.OK, (await AssignAsync(c, taskId, "P-0002", c.NurseB, c.NurseB, staleVersion)).StatusCode);
        var detail = await DetailAsync(c, taskId);
        var before = await TablesRowCountAsync(c);
        foreach (var by in new[] { c.Clerk, c.Dietitian })
        {
            var stale = await CloseWithEndAsync(c, taskId, "P-0002", by, taskVersion: staleVersion);
            Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
            var fresh = await CloseWithEndAsync(c, taskId, "P-0002", by, taskVersion: (int)detail["version"]!);
            Assert.Equal(HttpStatusCode.Forbidden, fresh.StatusCode);
            var wrongKey = await (await As(by)).PostAsync($"{Care}/tasks/{taskId}/close", new JsonObject
            {
                ["patientKey"] = Key("P-0003"), ["expectedVersion"] = (int)detail["version"]!, ["outcome"] = "transferred", ["note"] = "x",
                ["endEnrollment"] = new JsonObject { ["expectedVersion"] = (int)detail["enrollment"]!["version"]! },
            });
            Assert.Equal(HttpStatusCode.Forbidden, wrongKey.StatusCode);
        }
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(0, await EnrollmentEndedCountAsync(c));
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal(0, await AuditCountAsync(c, "care.task_closed"));
        Assert.Equal(0, await AuditCountAsync(c, "care.enrollment_ended"));
        // 台帳を終えない閉じ方は、事務の職員にもできる（K6 の「台帳は医師・看護師に頼む」の前提）
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.Clerk, "transferred")).StatusCode);
        Assert.Equal(0, await EnrollmentEndedCountAsync(c));
    }

    [Fact]
    public async Task END4_a_stale_enrollment_version_is_409_and_neither_the_task_nor_the_enrollment_changes()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var detail = await DetailAsync(c, taskId);
        var oldVersion = (int)detail["enrollment"]!["version"]!;
        // 主担当の変更で台帳の版が進む
        var enrollmentId = (string)detail["enrollment"]!["enrollmentId"]!;
        var primary = await (await As(c.NurseA)).PostAsync($"{Care}/enrollments/{enrollmentId}/primary-staff", new JsonObject
        {
            ["patientKey"] = Key("P-0002"), ["expectedVersion"] = oldVersion, ["primaryStaffId"] = c.NurseB.StaffId.ToString(),
        });
        Assert.Equal(HttpStatusCode.OK, primary.StatusCode);
        var before = await TablesRowCountAsync(c);
        var response = await CloseWithEndAsync(c, taskId, "P-0002", c.NurseA, enrollmentVersion: oldVersion);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.EndsWith("enrollment-version-conflict", await ProblemCodeAsync(response), StringComparison.Ordinal);
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(0, await EnrollmentEndedCountAsync(c));
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal(0, await AuditCountAsync(c, "care.task_closed"));
        // 読み直した版なら通る
        Assert.Equal(HttpStatusCode.OK, (await CloseWithEndAsync(c, taskId, "P-0002", c.NurseA)).StatusCode);
    }

    [Fact]
    public async Task END5_an_enrollment_already_ended_is_409_not_active_and_the_task_stays_open()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var detail = await DetailAsync(c, taskId);
        var enrollmentId = (string)detail["enrollment"]!["enrollmentId"]!;
        var ended = await (await As(c.Physician)).PostAsync($"{Care}/enrollments/{enrollmentId}/end", new JsonObject
        {
            ["patientKey"] = Key("P-0002"), ["expectedVersion"] = (int)detail["enrollment"]!["version"]!, ["reason"] = "other", ["note"] = "別の職員が先に終えた",
        });
        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        var response = await CloseWithEndAsync(c, taskId, "P-0002", c.NurseA, enrollmentVersion: (int)detail["enrollment"]!["version"]!);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True((await ProblemCodeAsync(response)).EndsWith("enrollment-not-active", StringComparison.Ordinal)
                    || (await ProblemCodeAsync(response)).EndsWith("enrollment-version-conflict", StringComparison.Ordinal));
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(0, await AuditCountAsync(c, "care.task_closed"));
    }

    [Fact]
    public async Task END6_end_enrollment_for_another_patients_key_or_another_clinics_task_changes_nothing()
    {
        var c = await SetUpCareAsync();
        var other = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        var taskId = await OpenCase02TaskAsync(c);
        var detail = await DetailAsync(c, taskId);
        var before = await TablesRowCountAsync(c);
        // 患者の鍵が作業の患者と違う（HZ-006）
        var mismatch = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{taskId}/close", new JsonObject
        {
            ["patientKey"] = Key("P-0003"), ["expectedVersion"] = (int)detail["version"]!, ["outcome"] = "transferred", ["note"] = "x",
            ["endEnrollment"] = new JsonObject { ["expectedVersion"] = (int)detail["enrollment"]!["version"]! },
        });
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.EndsWith("patient-mismatch", await ProblemCodeAsync(mismatch), StringComparison.Ordinal);
        // 別の医療機関の職員から見ると、この作業はない
        var foreign = await (await As(other.NurseA)).PostAsync($"{Care}/tasks/{taskId}/close", new JsonObject
        {
            ["patientKey"] = Key("P-0002"), ["expectedVersion"] = (int)detail["version"]!, ["outcome"] = "transferred", ["note"] = "x",
            ["endEnrollment"] = new JsonObject { ["expectedVersion"] = (int)detail["enrollment"]!["version"]! },
        });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(0, await EnrollmentEndedCountAsync(c));
        Assert.Equal(before, await TablesRowCountAsync(c));
    }

    [Fact]
    public async Task END7_sending_close_with_end_enrollment_twice_at_once_closes_once_and_ends_once()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var detail = await DetailAsync(c, taskId);
        var version = (int)detail["version"]!;
        var enrollmentVersion = (int)detail["enrollment"]!["version"]!;
        var results = await Task.WhenAll(
            CloseWithEndAsync(c, taskId, "P-0002", c.NurseA, enrollmentVersion, taskVersion: version),
            CloseWithEndAsync(c, taskId, "P-0002", c.NurseB, enrollmentVersion, taskVersion: version));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(1, await AuditCountAsync(c, "care.task_closed"));
        Assert.Equal(1, await AuditCountAsync(c, "care.enrollment_ended"));
        Assert.Equal(1, await EnrollmentEndedCountAsync(c));
    }

    // ---- 12.11 の7：閉じ方と記録の条件をサーバーでも確かめる ----

    [Fact]
    public async Task OUTCOME1_visit_confirmed_is_accepted_only_when_the_task_is_marked_no_longer_matching()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var before = await TablesRowCountAsync(c);
        var early = await CloseAsync(c, taskId, "P-0002", c.NurseA, "visit_confirmed");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, early.StatusCode);
        Assert.EndsWith("outcome-not-allowed", await ProblemCodeAsync(early), StringComparison.Ordinal);
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(before, await TablesRowCountAsync(c));
        // 受診が連携元に入り、次の抽出で「条件に当たらなくなった」の印が付くと閉じられる
        await PutSourceAsync(c, EncounterResource("enc-2-late", "pt-2", "finished", Today()));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal("no_longer_matching", await Db("SELECT last_match_state FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "visit_confirmed")).StatusCode);
        Assert.Equal("visit_confirmed", await Db("SELECT outcome FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
    }

    [Fact]
    public async Task OUTCOME2_unreachable_needs_an_attempt_that_is_not_retracted()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var none = await CloseAsync(c, taskId, "P-0002", c.NurseA, "unreachable");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.StatusCode);
        Assert.EndsWith("outcome-not-allowed", await ProblemCodeAsync(none), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "not_reached")).StatusCode);
        var attemptId = (string)(await DetailAsync(c, taskId))["contacts"]![0]!["attemptId"]!;
        var retract = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{taskId}/contacts/{attemptId}/retraction", new JsonObject
        {
            ["patientKey"] = Key("P-0002"), ["clientRequestId"] = Guid.NewGuid().ToString(), ["reason"] = "別の患者に記録した",
        });
        Assert.True(retract.IsSuccessStatusCode, $"誤記の印が {(int)retract.StatusCode}");
        // 誤記の印の付いた試みしかないときは、連絡がついていないことの根拠にならない
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "unreachable")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseA, "not_reached")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, "unreachable")).StatusCode);
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("other")]
    public async Task OUTCOME3_declined_and_other_need_a_note_that_is_not_blank(string outcome)
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var before = await TablesRowCountAsync(c);
        foreach (var note in new string?[] { null, "", "   ", "　\t" })
        {
            var response = await CloseAsync(c, taskId, "P-0002", c.NurseA, outcome, note: note);
            Assert.True(response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"メモ「{note}」で {(int)response.StatusCode}");
        }
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(c, taskId, "P-0002", c.NurseA, outcome, note: "本人から電話で聞いた（試験）")).StatusCode);
    }

    [Fact]
    public async Task OUTCOME4_cancel_other_and_contact_other_need_a_note()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var before = await TablesRowCountAsync(c);
        var cancel = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{taskId}/cancel", new JsonObject
        {
            ["patientKey"] = Key("P-0002"), ["expectedVersion"] = await TaskVersionAsync(c, taskId), ["reason"] = "other", ["note"] = "  ",
        });
        Assert.True(cancel.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest);
        foreach (var (method, result) in new[] { ("other", "reached"), ("phone", "other") })
        {
            var response = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{taskId}/contacts", new JsonObject
            {
                ["patientKey"] = Key("P-0002"), ["clientRequestId"] = Guid.NewGuid().ToString(), ["attemptedAt"] = Clock.GetUtcNow().AddMinutes(-5).ToString("o"),
                ["method"] = method, ["result"] = result, ["note"] = " ",
            });
            Assert.True(response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"{method}/{result} のメモなしで {(int)response.StatusCode}");
        }
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(before, await TablesRowCountAsync(c));
    }

    // ---- 12.11 の8：読めなかったことと、なかったことを分ける（PM の申し送り：決まった値に落とす） ----

    [Fact]
    public async Task UNREADABLE1_when_the_source_is_down_detail_and_list_say_unreadable_with_a_reason_from_the_closed_set_and_never_look_like_no_visit()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = false })).IsSuccessStatusCode);
        var detail = await DetailAsync(c, taskId);
        var row = (await ListTasksAsync(c, c.NurseA))[ItemsField]!.AsArray().Single(r => string.Equals((string?)r!["taskId"], taskId.ToString(), StringComparison.OrdinalIgnoreCase))!;
        foreach (var patient in new[] { detail["patient"]!, row["patient"]! })
        {
            Assert.False((bool?)patient["readable"]);
            Assert.Equal("source-unavailable", (string?)patient["unreadableReason"]);
            Assert.Null(patient["name"]);
        }
        // 受診や予定が「ない」とは、readable で見分けられる（値だけでは見分けられない）
        Assert.True(detail["lastVisitDate"] is null);
        // 連携元が戻ると、読める患者は理由を持たない
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = true })).IsSuccessStatusCode);
        var back = (await DetailAsync(c, taskId))["patient"]!;
        Assert.True((bool?)back["readable"]);
        Assert.Null(back["unreadableReason"]);
        Assert.Equal("readable", (string?)back["sourceState"]);
    }

    [Fact]
    public async Task UNREADABLE2_every_unreadable_reason_the_api_returns_is_one_of_the_agreed_values()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        // 連携元で別の人に入れ替わった（生年月日が違う）・連携元で見つからない
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002", birth: "1990-01-01"));
        var mismatch = (await DetailAsync(c, taskId))["patient"]!;
        Assert.False((bool?)mismatch["readable"]);
        Assert.Contains((string?)mismatch["unreadableReason"], ReadableReasons);
        await PutSourceAsync(c, PatientResource("pt-2", "P-9999"));
        var notFound = (await DetailAsync(c, taskId))["patient"]!;
        Assert.False((bool?)notFound["readable"]);
        Assert.Contains((string?)notFound["unreadableReason"], ReadableReasons);
        // 画面が状態の文に引ける値だけ（自由な文字列や例外の文を返さない）
        Assert.DoesNotContain("Exception", RawText(notFound), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UNREADABLE3_a_deceased_patient_is_readable_and_carries_the_source_state_so_the_screen_can_show_it_next_to_the_name()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, PatientResource("pt-2", "P-0002", deceased: true));
        var patient = (await DetailAsync(c, taskId))["patient"]!;
        Assert.True((bool?)patient["readable"]);
        Assert.Equal("deceased", (string?)patient["sourceState"]);
        Assert.Equal("架空　患者S02", (string?)patient["name"]);
    }

    // ---- 乱数で操作の順を入れ替えても成り立つこと（design-and-verification 3.5。防御：台帳と作業を片方だけ変えない、権限のない台帳の終了を書かない） ----

    [Theory]
    [InlineData(5561)]
    [InlineData(5562)]
    [InlineData(5563)]
    public async Task ORDER_close_with_end_enrollment_in_any_order_never_leaves_only_one_of_task_and_enrollment_changed(int seed)
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var random = new Random(seed);
        var log = new List<string>();
        for (var step = 0; step < 14 && await TaskStatusAsync(c, taskId) == "open"; step++)
        {
            var op = random.Next(6);
            log.Add($"{step}:op{op}");
            var detail = await DetailAsync(c, taskId);
            switch (op)
            {
                case 0: // 事務の職員が台帳つきで閉じようとする（常に拒まれる）
                    Assert.Equal(HttpStatusCode.Forbidden, (await CloseWithEndAsync(c, taskId, "P-0002", c.Clerk)).StatusCode);
                    break;
                case 1: // 台帳の版が古い
                    Assert.Equal(HttpStatusCode.Conflict, (await CloseWithEndAsync(c, taskId, "P-0002", c.NurseA, enrollmentVersion: (int)detail["enrollment"]!["version"]! + 7)).StatusCode);
                    break;
                case 2: // 別の患者の鍵
                    Assert.Equal(HttpStatusCode.Conflict, (await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{taskId}/close", new JsonObject
                    {
                        ["patientKey"] = Key("P-0003"), ["expectedVersion"] = (int)detail["version"]!, ["outcome"] = "transferred", ["note"] = "x",
                        ["endEnrollment"] = new JsonObject { ["expectedVersion"] = (int)detail["enrollment"]!["version"]! },
                    })).StatusCode);
                    break;
                case 3: // 台帳つきで他の閉じ方
                    Assert.Equal(HttpStatusCode.BadRequest, (await CloseWithEndAsync(c, taskId, "P-0002", c.NurseA, outcome: "other")).StatusCode);
                    break;
                case 4: // 連絡の記録（版が進む）
                    Assert.Equal(HttpStatusCode.Created, (await ContactAsync(c, taskId, "P-0002", c.NurseB)).StatusCode);
                    break;
                default: // 台帳を終えずに閉じる、または台帳つきで閉じる（どちらも通る）
                    var withEnd = random.Next(2) == 0;
                    var done = withEnd ? await CloseWithEndAsync(c, taskId, "P-0002", c.NurseA) : await CloseAsync(c, taskId, "P-0002", c.NurseA, "transferred");
                    Assert.Equal(HttpStatusCode.OK, done.StatusCode);
                    Assert.Equal(withEnd ? 1 : 0, await EnrollmentEndedCountAsync(c));
                    break;
            }
            // どの順でも：台帳が終わっているのは、作業が transferred で閉じたときだけ
            var closed = await TaskStatusAsync(c, taskId) != "open";
            Assert.True(await EnrollmentEndedCountAsync(c) == 0 || closed, $"seed={seed} 台帳だけが終わっている：{string.Join(",", log)}");
            Assert.Equal(closed ? 1 : 0, await AuditCountAsync(c, "care.task_closed"));
            Assert.Equal(await EnrollmentEndedCountAsync(c), await AuditCountAsync(c, "care.enrollment_ended"));
        }
    }
}
