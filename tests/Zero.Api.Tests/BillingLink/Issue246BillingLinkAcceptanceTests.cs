using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 模擬の会計連携（#246、リスクA）の受入試験：送る中身・権限・状態・失敗の場合の流れ。実装より先に qa が書いた（実装前なので全件失敗する。billing_link スキーマ・API・模擬の相手がまだない）。
/// 条件の出どころ：REQ-501 の1・3〜7、REQ-502 の1・2、REQ-503 の1・3・5・6、REQ-701（送信は医事職員）、REQ-703（医療機関の分離）、REQ-702（監査）。
/// 設計は docs/specs/billing-link.md（番号 B-01〜B-25 は 11.1 の表の番号）と visit-flow.md の 5.3・6.5・6.6・7.3〜7.5・8・9.1・11.1。
/// 並びと失敗の場合（動かない場合の試験）：応答しない・拒否・不明・届かなかった・部品の例外・二重に送る・別の患者・別の医療機関・権限がない・入力が不正。
/// 時間・故障・ログ・型・DB の守りは別のクラス（Issue246BillingLink*Tests）。
/// 実装の PR（#246）で Status=Pending を外した。
/// </summary>
public sealed class Issue246BillingLinkAcceptanceTests : BillingLinkTestBase
{
    private const string Unusual = "ZQ7731X";

    private static readonly (int, string)[] LedgerShape = [(1, "send"), (2, "inquire"), (3, "send")];
    private static readonly string[] OutcomesAfterResend = ["unknown", "not_found", "accepted"];
    private static readonly int[] AttemptNumbers = [1, 2, 3];
    private static readonly string[] ModesAfterResend = ["send", "inquire", "send"];

    // ======================= B-01：送る中身（REQ-501 の1） =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task B01_REQ501_1_what_the_mock_received_and_the_ledger_row_equal_the_encounter_and_the_link_and_extra_body_items_are_ignored()
    {
        var s = await SetUpReceptionAsync();
        var a = await FinalizedVisitAsync(s, 1, Unusual, s.Diabetes, "return");
        var b = await FinalizedVisitAsync(s, 2, "ZQ8842Z", s.Internal, "first");
        var encounter = await GetEncounterAsync(s.Clerk, a.EncounterId);
        var serviceDate = (string)encounter["serviceDate"]!;

        // 本文の余計な項目（診療日・患者番号）は使われない（要求の本文から取るのは idempotencyKey と患者の照合の patientId だけ。6.1）
        var key = Guid.NewGuid();
        var response = await s.Clerk.PostAsync($"{Enc}/{a.EncounterId}/billing-submissions", new JsonObject
        {
            ["idempotencyKey"] = key.ToString(),
            ["patientId"] = a.PatientId,
            ["serviceDate"] = "2000-01-01",
            ["externalPatientNumber"] = "ZQ0000Y",
            ["departmentCode"] = "01",
            ["visitKind"] = "first",
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // 201 でなく 200（6.1。同じ鍵の送り直しと同じ形にするため）
        Assert.Equal("accepted", Status(StateOf((await JsonOf(response))!)));

        var mock = Mock();
        var received = Assert.Single(mock.Received(s.Tenant.Id));
        Assert.Contains(a.EncounterId, received);
        Assert.Contains(Unusual, received);
        Assert.Contains(serviceDate, received);
        Assert.Contains("03", received); // 診療科の符号（糖尿病内科）
        Assert.Contains(s.PhysicianStaff.StaffId.ToString("D"), received);
        Assert.Contains(received, v => string.Equals(v, "Return", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("1", received); // 確定した記録の件数
        Assert.DoesNotContain("2000-01-01", received);
        Assert.DoesNotContain("ZQ0000Y", received);
        Assert.DoesNotContain("ZQ8842Z", received);
        Assert.DoesNotContain(b.EncounterId, received);

        const string Sql = """
            SELECT s.encounter_id::text, s.patient_id::text, s.external_patient_number, s.service_date::text, s.department_code,
                   s.attending_physician::text, s.visit_kind, s.finalized_record_count, s.physician_code, s.generation, s.kind, s.requested_by::text,
                   s.idempotency_key::text, (SELECT a.attempt_key::text FROM billing_link.submission_attempt a WHERE a.submission_id = s.id AND a.attempt_number = 1),
                   (SELECT a.mode FROM billing_link.submission_attempt a WHERE a.submission_id = s.id AND a.attempt_number = 1)
            FROM billing_link.submission s WHERE s.tenant_id = @t
            """;
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(Sql, connection);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(a.EncounterId, reader.GetString(0));
        Assert.Equal(a.PatientId, reader.GetString(1));
        Assert.Equal(Unusual, reader.GetString(2));
        Assert.Equal(serviceDate, reader.GetString(3));
        Assert.Equal("03", reader.GetString(4));
        Assert.Equal(s.PhysicianStaff.StaffId.ToString("D"), reader.GetString(5));
        Assert.Equal("return", reader.GetString(6));
        Assert.Equal(1, reader.GetInt32(7));
        Assert.Equal("D0001", reader.GetString(8)); // 医師の符号は担当医の対応表の値（#427 で M2.5 の「常に NULL」から変わった。billing-link-m3.md 4.2）
        Assert.Equal(1, reader.GetInt32(9));
        Assert.Equal("visit_registration", reader.GetString(10));
        Assert.Equal(s.ClerkStaffId.ToString("D"), reader.GetString(11));
        Assert.Equal(key.ToString("D"), reader.GetString(12));
        Assert.Equal(key.ToString("D"), reader.GetString(13)); // 試行1の鍵は idempotencyKey（6.1）
        Assert.Equal("send", reader.GetString(14));
        Assert.False(await reader.ReadAsync(Ct)); // 送ったのは1件だけ。送っていない患者 B の送信の行はない

        // 内容は患者番号を除いて返す：台帳の読み出しに患者番号が出ない（7.3）
        Assert.DoesNotContain(Unusual, await (await GetBillingAsync(s.Clerk, a.EncounterId)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task B01_REQ501_1_two_patients_sent_in_turn_each_reach_the_mock_with_their_own_values()
    {
        var s = await SetUpReceptionAsync();
        var a = await FinalizedVisitAsync(s, 1, "ZQ1111A");
        var b = await FinalizedVisitAsync(s, 2, "ZQ2222B", s.Diabetes);
        await SubmitOkAsync(s.Clerk, a);
        await SubmitOkAsync(s.Clerk, b);

        var received = Mock().Received(s.Tenant.Id);
        Assert.Equal(2, received.Count);
        var ofA = Assert.Single(received, r => r.Contains(a.EncounterId));
        var ofB = Assert.Single(received, r => r.Contains(b.EncounterId));
        Assert.Contains("ZQ1111A", ofA);
        Assert.DoesNotContain("ZQ2222B", ofA);
        Assert.Contains("ZQ2222B", ofB);
        Assert.DoesNotContain("ZQ1111A", ofB);
        Assert.Contains("01", ofA);
        Assert.Contains("03", ofB);
    }

    // ======================= B-03：確定した記録がない・患者の対応がない（REQ-501 の1・5） =======================

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [InlineData("accepted_with_draft")]
    [InlineData("in_examination_with_draft")]
    public async Task B03_REQ501_1_an_encounter_without_a_finalized_record_cannot_be_sent_and_nothing_is_written_or_delivered(string situation)
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, Unusual, finalize: false);
        if (situation == "in_examination_with_draft")
            Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, v.EncounterId, v.PatientId)).StatusCode);

        var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Problem("no-finalized-record"), await ProblemTypeAsync(response));
        Assert.Equal(0, await SubmissionsAsync(s.Tenant));
        Assert.Equal(0, await AttemptsAsync(s.Tenant));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
        Assert.NotEqual("awaiting_billing", await StatusOfAsync(s.Clerk, v.EncounterId)); // 受付の状態も「会計待ち」にならない
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    public async Task B03_REQ501_5_without_a_patient_link_the_submission_is_refused_and_nothing_reaches_the_mock()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, Unusual, link: false);

        var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Problem("patient-link-missing"), await ProblemTypeAsync(response));
        Assert.Equal(0, await SubmissionsAsync(s.Tenant));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, v.EncounterId));
    }

    // ======================= 患者の対応づけ（REQ-501 の5。visit-flow.md 7.3・6.5 の対応づけ） =======================

    [Fact]
    [Trait("Req", "REQ-501-5")]
    public async Task REQ501_5_a_link_is_stored_returned_to_those_who_may_view_it_and_is_null_before_it_exists()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Distinct(1));
        var before = await s.Clerk.GetAsync($"/api/patients/{patient.Id}/receipt-system-link");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var beforeBody = await JsonOf(before);
        Assert.True(beforeBody is null || beforeBody["externalPatientNumber"] is null, "対応がないときは null");

        await LinkReceiptOkAsync(s.Clerk, patient.Id, Unusual, patient.Number);

        foreach (var viewer in new[] { s.Clerk, s.Physician })
        {
            var read = await viewer.GetAsync($"/api/patients/{patient.Id}/receipt-system-link");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.Equal(Unusual, (string)(await JsonOf(read))!["externalPatientNumber"]!);
        }

        Assert.Equal(1, await CountAsync("patient_link", s.Tenant));
        Assert.Equal(1, await CountAsync("patient_link_current", s.Tenant));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.patient_linked", patient.Id));
        Assert.False(await AuditRowsContainAsync(s.Tenant, Unusual), "監査ログにレセコンの患者番号を入れない（REQ-704 の2）");
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    public async Task REQ501_5_linking_conflicts_are_409_and_add_nothing_wrong_confirmation_existing_link_and_a_number_already_used_by_another_patient()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Distinct(1));
        var p2 = await RegisterOkAsync(s.Clerk, Distinct(2));

        // 画面が表示していた患者番号（confirmedPatientNumber）が、パスの患者と違う（別の患者の画面のまま送った）
        var mismatch = await LinkReceiptAsync(s.Clerk, p1.Id, Unusual, p2.Number);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Equal(Problem("patient-number-mismatch"), await ProblemTypeAsync(mismatch));
        Assert.Equal(0, await CountAsync("patient_link", s.Tenant));

        await LinkReceiptOkAsync(s.Clerk, p1.Id, Unusual, p1.Number);

        // 既に対応がある患者（同じ番号でも、別の番号でも）
        foreach (var number in new[] { Unusual, "ZQ0099Y" })
        {
            var again = await LinkReceiptAsync(s.Clerk, p1.Id, number, p1.Number);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            Assert.Equal(Problem("patient-link-exists"), await ProblemTypeAsync(again));
        }

        // 打ち間違いで、既に別の患者の番号を入れる。相手の患者を示さない
        var used = await LinkReceiptAsync(s.Clerk, p2.Id, Unusual, p2.Number);
        Assert.Equal(HttpStatusCode.Conflict, used.StatusCode);
        Assert.Equal(Problem("external-number-in-use"), await ProblemTypeAsync(used));
        var usedText = await used.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(p1.Id, usedText, StringComparison.Ordinal);
        IdentifierNoise.AssertNumberNotShown(p1.Number, usedText); // 日付・traceId と重なっても落ちない（#705）
        Assert.DoesNotContain(Unusual, usedText, StringComparison.Ordinal);

        Assert.Equal(1, await CountAsync("patient_link", s.Tenant));
        Assert.Equal(1, await CountAsync("patient_link_current", s.Tenant));
        Assert.Null((await JsonOf(await s.Clerk.GetAsync($"/api/patients/{p2.Id}/receipt-system-link")))?["externalPatientNumber"]);
    }

    [Theory]
    [Trait("Req", "REQ-501-5")]
    [Trait("Req", "REQ-501-6")]
    [InlineData("ZQ7731X!")]
    [InlineData("ZQ7731X\n")] // 末尾の改行（.NET の $ は改行の前でも一致する。\z で拒む。billing-link.md 4.2）
    [InlineData("\nZQ7731X")]
    [InlineData(" ZQ7731X")]
    [InlineData("ZQ7731X ")]
    [InlineData("ZQ 7731X")]
    [InlineData("ＺＱ７７３１Ｘ")] // 全角はサーバーは直さずに拒む
    [InlineData("ZQ-7731X")]
    [InlineData("")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")] // 21文字
    public async Task REQ501_5_an_external_number_that_does_not_fit_the_shape_is_400_without_echoing_it_and_adds_nothing(string bad)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Distinct(1));

        var response = await LinkReceiptAsync(s.Clerk, patient.Id, bad, patient.Number);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Ct);
        foreach (var fragment in new[] { "ZQ7731X", "ＺＱ", "ABCDEFGHIJ" })
            Assert.DoesNotContain(fragment, text, StringComparison.Ordinal); // 値を本文に写さない
        Assert.Equal(0, await CountAsync("patient_link", s.Tenant));
        Assert.Equal(0, await CountAsync("patient_link_current", s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    public async Task REQ501_5_a_twenty_character_number_and_a_single_digit_are_accepted()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Distinct(1));
        var p2 = await RegisterOkAsync(s.Clerk, Distinct(2));

        await LinkReceiptOkAsync(s.Clerk, p1.Id, "ABCDEFGHIJKLMNOPQRST", p1.Number);
        await LinkReceiptOkAsync(s.Clerk, p2.Id, "7", p2.Number);

        Assert.Equal(2, await CountAsync("patient_link", s.Tenant));
    }

    // ======================= B-02：送信は医事職員の操作（権限）・未認証・偽造リクエスト対策 =======================

    [Theory]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-501-2")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task B02_REQ501_2_only_a_clerk_can_link_submit_inquire_or_resend_others_get_403_and_nothing_is_written(Role role)
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99003"); // 拒否（送り直しの試験まで進められる）
        var other = await FinalizedVisitAsync(s, 2, "ZQ2222B", link: false);
        var rejected = await SubmitOkAsync(s.Clerk, v);
        var submissionId = SubmissionIdOf(rejected);
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);
        var attemptsBefore = await AttemptsAsync(s.Tenant);
        var deniedBefore = Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM access.authorization_denial"), System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(HttpStatusCode.Forbidden, (await LinkReceiptAsync(user, other.PatientId, "ZQ2222B", other.ZeroNumber)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SubmitAsync(user, v.EncounterId, v.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await InquireAsync(user, submissionId, v.PatientId, v.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ResendAsync(user, submissionId, v.PatientId, v.EncounterId)).StatusCode);

        Assert.Equal(attemptsBefore, await AttemptsAsync(s.Tenant));
        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
        Assert.Equal(1, await CountAsync("patient_link", s.Tenant));
        var deniedAfter = Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM access.authorization_denial"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(deniedAfter >= deniedBefore + 4, "拒否の記録が残る（口の数だけ）");
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Theory]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Physician, true)]
    [InlineData(Role.Nurse, true)]
    [InlineData(Role.Clerk, true)]
    [InlineData(Role.Dietitian, false)]
    [InlineData(Role.Admin, false)]
    public async Task B02_billing_operate_view_reads_the_ledger_and_the_link_physicians_nurses_and_clerks_only(Role role, bool allowed)
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, Unusual);
        await SubmitOkAsync(s.Clerk, v);
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);

        var ledger = await GetBillingAsync(user, v.EncounterId);
        var link = await user.GetAsync($"/api/patients/{v.PatientId}/receipt-system-link");

        var expected = allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
        Assert.Equal(expected, ledger.StatusCode);
        Assert.Equal(expected, link.StatusCode);
        if (!allowed)
        {
            Assert.DoesNotContain(Unusual, await ledger.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            Assert.DoesNotContain(Unusual, await link.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task B02_unauthenticated_requests_are_401_and_a_post_without_the_forgery_token_is_400_for_each_route()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99003");
        var state = await SubmitOkAsync(s.Clerk, v);
        var submissionId = SubmissionIdOf(state);
        var anonymous = NewBrowser();
        var attempts = await AttemptsAsync(s.Tenant);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SubmitAsync(anonymous, v.EncounterId, v.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await InquireAsync(anonymous, submissionId, v.PatientId, v.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ResendAsync(anonymous, submissionId, v.PatientId, v.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetBillingAsync(anonymous, v.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LinkReceiptAsync(anonymous, v.PatientId, "ZQ0001Y", v.ZeroNumber)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/patients/{v.PatientId}/receipt-system-link")).StatusCode);

        // 口の数だけ（4つの POST）
        var forgeryCases = new (string Path, JsonObject Body)[]
        {
            ($"{Enc}/{v.EncounterId}/billing-submissions", new JsonObject { ["idempotencyKey"] = Guid.NewGuid().ToString(), ["patientId"] = v.PatientId }),
            ($"{Billing}/{submissionId}/inquiries", new JsonObject { ["attemptKey"] = Guid.NewGuid().ToString(), ["patientId"] = v.PatientId, ["encounterId"] = v.EncounterId }),
            ($"{Billing}/{submissionId}/resends", new JsonObject { ["attemptKey"] = Guid.NewGuid().ToString(), ["patientId"] = v.PatientId, ["encounterId"] = v.EncounterId }),
            ($"/api/patients/{v.PatientId}/receipt-system-link", new JsonObject { ["externalPatientNumber"] = "ZQ0001Y", ["confirmedPatientNumber"] = v.ZeroNumber }),
        };
        foreach (var (path, body) in forgeryCases)
            Assert.Equal(HttpStatusCode.BadRequest, (await s.Clerk.SendAsync(HttpMethod.Post, path, body, withAntiforgery: false)).StatusCode);

        Assert.Equal(attempts, await AttemptsAsync(s.Tenant));
        Assert.Equal(1, await CountAsync("patient_link", s.Tenant));
    }

    // ======================= REQ-503 の1・3・5：故障の値ごとの流れ（B-05〜B-09、visit-flow.md 11.1） =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task B06_REQ503_3_5_when_the_mock_received_it_but_never_answered_the_send_is_unknown_timeout_the_inquiry_finds_it_and_it_is_registered_once()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99001");

        var sent = await SubmitOkAsync(s.Clerk, v); // 部品の上限（試験では BillingLinkTestBase.AdapterTimeout）で終わる
        var submissionId = SubmissionIdOf(sent);
        Assert.Equal("unknown", Status(sent));
        Assert.True((bool)sent["needsInquiry"]!);
        Assert.Equal("send", (string)sent["lastAttempt"]!["mode"]!);
        Assert.Equal("unknown", (string)sent["lastAttempt"]!["outcome"]!);
        Assert.Equal("timeout", (string)sent["lastAttempt"]!["unknownCause"]!);
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id)); // 届いている
        Assert.Equal("awaiting_billing", await StatusOfAsync(s.Clerk, v.EncounterId)); // 会計待ちは、結果を待たずに送信の操作の時点で（6.5）

        // 不明のままの送り直しは、照会が先（REQ-503 の3）。試行は増えない
        var early = await ResendAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal(Problem("inquiry-required"), await ProblemTypeAsync(early));
        Assert.Equal("unknown", Status(StateOf((await JsonOf(early))!)));
        Assert.Equal(1, await AttemptsAsync(s.Tenant));

        var found = await InquireOkAsync(s.Clerk, v, submissionId);

        Assert.Equal("accepted", Status(found));
        Assert.Equal("inquire", (string)found["lastAttempt"]!["mode"]!);
        Assert.Equal("found", (string)found["lastAttempt"]!["outcome"]!);
        Assert.False(string.IsNullOrEmpty((string?)found["externalVisitRef"])); // 受理になった試行の相手の識別子
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id)); // 二重に登録されていない
        Assert.Equal("accepted", Status(await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId)));
        var ledger = await LedgerAsync(submissionId);
        Assert.Equal(2, ledger.Count);
        Assert.Equal(("send", "unknown", "timeout"), (ledger[0].Mode, ledger[0].Outcome, ledger[0].Cause));
        Assert.Equal(("inquire", "found"), (ledger[1].Mode, ledger[1].Outcome));
        Assert.NotNull(ledger[1].Ref);

        // 受理の後は、照会も送り直しも要らない
        Assert.Equal(Problem("already-accepted"), await ProblemTypeAsync(await ResendAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId)));
        Assert.Equal(Problem("inquiry-not-needed"), await ProblemTypeAsync(await InquireAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId)));
        Assert.Equal(2, await AttemptsAsync(s.Tenant));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task B07_REQ503_3_5_when_the_mock_never_received_it_the_inquiry_says_not_sent_and_the_resend_is_registered_once_with_the_same_content()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99002", s.Diabetes, "return");

        var sent = await SubmitOkAsync(s.Clerk, v);
        var submissionId = SubmissionIdOf(sent);
        Assert.Equal("unknown", Status(sent));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id)); // 届いていない

        var notFound = await InquireOkAsync(s.Clerk, v, submissionId);

        Assert.Equal("not_submitted", Status(notFound));
        Assert.True((bool)notFound["previousAttemptNotDelivered"]!); // 「前回は届かなかった」の印
        Assert.Equal("not_found", (string)notFound["lastAttempt"]!["outcome"]!);
        Assert.Equal(submissionId, SubmissionIdOf(notFound));
        await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);

        var resent = await ResendOkAsync(s.Clerk, v, submissionId);

        Assert.Equal("accepted", Status(resent));
        Assert.Equal("send", (string)resent["lastAttempt"]!["mode"]!);
        var received = Assert.Single(Mock().Received(s.Tenant.Id)); // 二重に登録されていない
        Assert.Contains("99002", received); // 内容は送信の行の値のまま（新しく組み立てない。6.6）
        Assert.Contains(v.EncounterId, received);
        Assert.Contains("03", received);
        Assert.Contains(received, x => string.Equals(x, "Return", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, await SubmissionsAsync(s.Tenant)); // 送信は1つのまま、試行が3つ
        var ledger = await LedgerAsync(submissionId);
        Assert.Equal(LedgerShape, ledger.Select(r => (r.Number, r.Mode)).ToArray());
        Assert.Equal(OutcomesAfterResend, ledger.Select(r => r.Outcome).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task B05_REQ503_3_5_when_the_inquiry_is_unknown_too_resending_is_refused_until_a_second_inquiry_finds_it_and_the_mock_has_one_visit()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99007");

        var sent = await SubmitOkAsync(s.Clerk, v); // 受け付けて記憶に残してから、すぐ Unknown(Timeout)
        var submissionId = SubmissionIdOf(sent);
        Assert.Equal("unknown", Status(sent));
        Assert.Equal("timeout", (string)sent["lastAttempt"]!["unknownCause"]!);
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));

        var firstInquiry = await InquireOkAsync(s.Clerk, v, submissionId); // 照会の1回目も Unknown(Timeout)（送信と照会は別に数える）
        Assert.Equal("unknown", Status(firstInquiry));
        Assert.Equal("inquire", (string)firstInquiry["lastAttempt"]!["mode"]!);
        Assert.Equal("timeout", (string)firstInquiry["lastAttempt"]!["unknownCause"]!);

        var resend = await ResendAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId);
        Assert.Equal(HttpStatusCode.Conflict, resend.StatusCode);
        Assert.Equal(Problem("inquiry-required"), await ProblemTypeAsync(resend)); // 不明の間は送り直せない

        var secondInquiry = await InquireOkAsync(s.Clerk, v, submissionId);

        Assert.Equal("accepted", Status(secondInquiry));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
        Assert.Equal(3, await AttemptsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-1")]
    public async Task REQ503_1_a_business_error_is_rejected_with_the_code_and_resending_keeps_the_same_answer_and_never_delivers()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99003");

        var sent = await SubmitOkAsync(s.Clerk, v);

        Assert.Equal("rejected", Status(sent));
        Assert.Equal("business_error", (string)sent["rejectionCategory"]!);
        Assert.Equal("E99", (string)sent["lastAttempt"]!["errorCode"]!);
        Assert.Equal("rejected", (string)sent["lastAttempt"]!["outcome"]!);
        Assert.False((bool)sent["needsInquiry"]!);
        await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);

        var again = await ResendOkAsync(s.Clerk, v, SubmissionIdOf(sent)); // 拒否は送り直せる。99003 はいつも拒否

        Assert.Equal("rejected", Status(again));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
        Assert.Equal(2, await AttemptsAsync(s.Tenant));
        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-1")]
    public async Task REQ503_1_not_delivered_is_not_submitted_with_the_previous_failure_mark_and_the_resend_is_accepted()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99004");

        var sent = await SubmitOkAsync(s.Clerk, v);

        Assert.Equal("not_submitted", Status(sent));
        Assert.True((bool)sent["previousAttemptNotDelivered"]!);
        Assert.Equal("not_delivered", (string)sent["lastAttempt"]!["outcome"]!);
        Assert.False((bool)sent["needsInquiry"]!);
        Assert.NotNull(SubmissionIdOf(sent)); // 送信の行はある（照会・送り直しのパスに使う）
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
        await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);

        var resent = await ResendOkAsync(s.Clerk, v, SubmissionIdOf(sent)); // 照会なしで送り直せる

        Assert.Equal("accepted", Status(resent));
        Assert.False((bool)resent["previousAttemptNotDelivered"]!);
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-1")]
    public async Task REQ503_1_another_terminal_in_use_is_rejected_in_that_category_and_the_resend_is_accepted()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99005");

        var sent = await SubmitOkAsync(s.Clerk, v);

        Assert.Equal("rejected", Status(sent));
        Assert.Equal("other_terminal_in_use", (string)sent["rejectionCategory"]!);
        Assert.Equal("other_terminal_in_use", (string)sent["lastAttempt"]!["outcome"]!);
        Assert.Equal("90", (string)sent["lastAttempt"]!["errorCode"]!);
        await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);

        var resent = await ResendOkAsync(s.Clerk, v, SubmissionIdOf(sent));

        Assert.Equal("accepted", Status(resent));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-1")]
    public async Task B09_REQ503_1_an_authentication_failure_is_rejected_in_that_category_and_the_resend_is_accepted()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99008");

        var sent = await SubmitOkAsync(s.Clerk, v);

        Assert.Equal("rejected", Status(sent));
        Assert.Equal("auth_failure", (string)sent["rejectionCategory"]!);
        Assert.Equal("auth_failure", (string)sent["lastAttempt"]!["outcome"]!);
        await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);

        var resent = await ResendOkAsync(s.Clerk, v, SubmissionIdOf(sent));

        Assert.Equal("accepted", Status(resent));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-1")]
    public async Task REQ503_1_a_patient_the_other_side_does_not_know_is_rejected_with_its_code_and_is_never_found()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99009");

        var sent = await SubmitOkAsync(s.Clerk, v);

        Assert.Equal("rejected", Status(sent));
        Assert.Equal("E10", (string)sent["lastAttempt"]!["errorCode"]!);
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-1")]
    [Trait("Req", "REQ-501-6")]
    public async Task B08_REQ503_1_a_part_that_throws_becomes_unknown_adapter_fault_and_the_exception_text_is_in_neither_the_answer_nor_the_log()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99006");

        var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // 部品の不具合を要求の外へ漏らさない（200 か 409 か 503 で終わる。8節）
        var sent = StateOf(JsonNode.Parse(text)!);
        Assert.Equal("unknown", Status(sent));
        Assert.Equal("adapter_fault", (string)sent["lastAttempt"]!["unknownCause"]!);
        IdentifierNoise.AssertNumberNotShown("99006", text); // 時刻の小数部（.499006 など）や ID の数字の並びを除いて照らす（#705・#714）
        Assert.DoesNotContain("Exception", text, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", text, StringComparison.Ordinal);
        AssertNoWordInLogs("99006");
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("   at Zero.ReceiptSystem", StringComparison.Ordinal)); // 例外の型の名前だけ。呼び出しの跡（ToString）を出さない
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));

        // 照会で未送信と分かり、送り直しで受理になる
        var inquiry = await InquireOkAsync(s.Clerk, v, SubmissionIdOf(sent));
        Assert.Equal("not_submitted", Status(inquiry));
        Assert.True((bool)inquiry["previousAttemptNotDelivered"]!);
        Assert.Equal("accepted", Status(await ResendOkAsync(s.Clerk, v, SubmissionIdOf(sent))));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    // ======================= B-04：連携の状態（REQ-502 の1・2）。受付一覧の行と state が同じ値 =======================

    [Fact]
    [Trait("Req", "REQ-502-1")]
    [Trait("Req", "REQ-502-2")]
    public async Task B04_REQ502_1_2_every_row_of_the_status_table_gives_the_same_value_in_the_encounter_list_and_in_state()
    {
        var s = await SetUpReceptionAsync();

        // 送信がない
        var none = await FinalizedVisitAsync(s, 1, "ZQ0001X");
        var noneState = await AssertListAndStateAgreeAsync(s.Clerk, none.EncounterId);
        Assert.Equal("not_submitted", Status(noneState));
        Assert.False((bool)noneState["previousAttemptNotDelivered"]!);
        Assert.Null(noneState["submissionId"]);
        Assert.Null(noneState["lastAttempt"]);

        // send × accepted
        var accepted = await FinalizedVisitAsync(s, 2, "ZQ0002X");
        await SubmitOkAsync(s.Clerk, accepted);
        var acceptedState = await AssertListAndStateAgreeAsync(s.Clerk, accepted.EncounterId);
        Assert.Equal("accepted", Status(acceptedState));
        Assert.False(string.IsNullOrEmpty((string?)acceptedState["externalVisitRef"]));

        // send × rejected・auth_failure・other_terminal_in_use（分類つき）
        foreach (var (person, external, category) in new[] { (3, "99003", "business_error"), (4, "99008", "auth_failure"), (5, "99005", "other_terminal_in_use") })
        {
            var rejected = await FinalizedVisitAsync(s, person, external);
            await SubmitOkAsync(s.Clerk, rejected);
            var state = await AssertListAndStateAgreeAsync(s.Clerk, rejected.EncounterId);
            Assert.Equal("rejected", Status(state));
            Assert.Equal(category, (string)state["rejectionCategory"]!);
        }

        // send × not_delivered → 未送信（前回届かなかった）
        var notDelivered = await FinalizedVisitAsync(s, 6, "99004");
        await SubmitOkAsync(s.Clerk, notDelivered);
        var notDeliveredState = await AssertListAndStateAgreeAsync(s.Clerk, notDelivered.EncounterId);
        Assert.Equal("not_submitted", Status(notDeliveredState));
        Assert.True((bool)notDeliveredState["previousAttemptNotDelivered"]!);

        // inquire × not_found → 未送信（前回届かなかった）
        var notFound = await FinalizedVisitAsync(s, 7, "99002");
        var notFoundSent = await SubmitOkAsync(s.Clerk, notFound);
        await InquireOkAsync(s.Clerk, notFound, SubmissionIdOf(notFoundSent));
        var notFoundState = await AssertListAndStateAgreeAsync(s.Clerk, notFound.EncounterId);
        Assert.Equal("not_submitted", Status(notFoundState));
        Assert.True((bool)notFoundState["previousAttemptNotDelivered"]!);

        // inquire × found → 受理
        var found = await FinalizedVisitAsync(s, 8, "99001");
        var foundSent = await SubmitOkAsync(s.Clerk, found);
        await InquireOkAsync(s.Clerk, found, SubmissionIdOf(foundSent));
        Assert.Equal("accepted", Status(await AssertListAndStateAgreeAsync(s.Clerk, found.EncounterId)));

        // 結果が unknown（send）
        var unknown = await FinalizedVisitAsync(s, 9, "99006");
        await SubmitOkAsync(s.Clerk, unknown);
        var unknownState = await AssertListAndStateAgreeAsync(s.Clerk, unknown.EncounterId);
        Assert.Equal("unknown", Status(unknownState));
        Assert.True((bool)unknownState["needsInquiry"]!);

        // 結果が unknown（inquire）
        var unknownInquiry = await FinalizedVisitAsync(s, 10, "99007");
        var unknownInquirySent = await SubmitOkAsync(s.Clerk, unknownInquiry);
        await InquireOkAsync(s.Clerk, unknownInquiry, SubmissionIdOf(unknownInquirySent));
        Assert.Equal("unknown", Status(await AssertListAndStateAgreeAsync(s.Clerk, unknownInquiry.EncounterId)));
    }

    [Fact]
    [Trait("Req", "REQ-502-1")]
    [Trait("Req", "REQ-503-6")]
    public async Task B04_REQ502_1_an_attempt_without_a_result_is_sending_until_the_deadline_and_unknown_after_it_in_both_the_list_and_state()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, Unusual);
        await BlockResultInsertsAsync(true); // 結果を書くトランザクション2を失敗させる（試行の行だけが残る）
        try
        {
            var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(Problem("attempt-result-not-recorded"), await ProblemTypeAsync(response));
        }
        finally
        {
            await BlockResultInsertsAsync(false);
        }

        Assert.Equal(1, await AttemptsAsync(s.Tenant));
        Assert.Equal(0, await ResultsAsync(s.Tenant));
        var sending = await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId); // 期限の前：送信中
        Assert.Equal("sending", Status(sending));
        Assert.Null(sending["lastAttempt"]!["finishedAt"]);
        Assert.Null(sending["lastAttempt"]!["outcome"]);

        await MakeAttemptsOldAsync(s.Tenant, SubmissionIdOf(sending)); // 期限の後：不明
        var unknown = await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);

        Assert.Equal("unknown", Status(unknown));
        Assert.True((bool)unknown["needsInquiry"]!);
        // 送信は届いて受理されている（結果だけ書けなかった）ので、照会で見つかる。二重に登録されない
        Assert.Equal("accepted", Status(await InquireOkAsync(s.Clerk, v, SubmissionIdOf(unknown))));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    // ======================= B-04b：同じ日・同じ診療科の2つ目の受付の印と 409（HZ-107） =======================

    [Theory]
    [Trait("Req", "REQ-502-1")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("ZQ7731X", "accepted", 1)]
    [InlineData("99003", "rejected", 0)] // 1つ目が拒否でも、2つ目の印は立つ（「1つ目が受理した」ことを意味しない。PR #282 の臨床安全の推奨1）
    [InlineData("99004", "not_submitted", 0)] // 1つ目が届かなかった（前回届かなかった）でも、2つ目の印は立つ
    [InlineData("99001", "unknown", 1)] // 1つ目が不明のままでも
    public async Task B04b_the_second_encounter_of_the_same_day_and_department_is_marked_and_cannot_be_sent_whatever_state_the_first_one_is_in(string firstExternal, string firstStatus, int deliveredToMock)
    {
        var s = await SetUpReceptionAsync();
        var first = await FinalizedVisitAsync(s, 1, firstExternal);
        var firstSent = await SubmitOkAsync(s.Clerk, first);
        Assert.Equal(firstStatus, Status(firstSent));
        var second = await FinalizedVisitAsync(s, 1, firstExternal, existingPatientId: first.PatientId, existingZeroNumber: first.ZeroNumber, sameDayReason: "架空の理由：検査結果の説明のため再度受付");

        var secondState = await AssertListAndStateAgreeAsync(s.Clerk, second.EncounterId);
        var secondRow = RowOf(await ListAsync(s.Clerk), second.EncounterId)!["billing"]!;

        Assert.Equal("not_submitted", Status(secondState));
        Assert.True((bool)secondState["sameDayVisitSubmittedElsewhere"]!); // 一覧と state の両方
        Assert.True((bool)secondRow["sameDayVisitSubmittedElsewhere"]!);
        Assert.False((bool)secondState["previousAttemptNotDelivered"]!); // この受付の送信はないので、前回の印は付かない
        Assert.Null(secondState["submissionId"]);
        // 1つ目の行は自分の状態のまま（印は立たない。1つ目は別の受付の送信を持たない）
        var firstState = await AssertListAndStateAgreeAsync(s.Clerk, first.EncounterId);
        Assert.Equal(firstStatus, Status(firstState));
        Assert.False((bool)firstState["sameDayVisitSubmittedElsewhere"]!);

        var refused = await SubmitAsync(s.Clerk, second.EncounterId, second.PatientId);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(Problem("same-day-visit-already-submitted"), await ProblemTypeAsync(refused));
        Assert.Equal(first.EncounterId, (string?)(await JsonOf(refused))!["encounterId"]); // 同じ患者の受付なので、その受付の ID を返す
        Assert.Equal(1, await SubmissionsAsync(s.Tenant)); // 2つ目は何も足さない
        Assert.Equal(deliveredToMock, Mock().ReceivedCount(s.Tenant.Id)); // 部品は呼ばない
        Assert.Equal("not_submitted", Status(await AssertListAndStateAgreeAsync(s.Clerk, second.EncounterId))); // 「受理」にならない
    }

    [Fact]
    [Trait("Req", "REQ-502-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task B04b_the_mark_is_off_while_the_first_has_no_submission_for_another_patient_and_for_another_department()
    {
        var s = await SetUpReceptionAsync();
        var a1 = await FinalizedVisitAsync(s, 1, "ZQ0001A");
        var a2 = await FinalizedVisitAsync(s, 1, "ZQ0001A", existingPatientId: a1.PatientId, existingZeroNumber: a1.ZeroNumber, sameDayReason: "架空の理由：再度受付");
        // 1つ目がまだ送られていない間は、どちらの行も印なし
        Assert.False((bool)(await AssertListAndStateAgreeAsync(s.Clerk, a1.EncounterId))["sameDayVisitSubmittedElsewhere"]!);
        Assert.False((bool)(await AssertListAndStateAgreeAsync(s.Clerk, a2.EncounterId))["sameDayVisitSubmittedElsewhere"]!);

        // 別の患者の同じ日・同じ診療科の送信は、印にならない（別の患者の受付があることを印で漏らさない）
        var other = await FinalizedVisitAsync(s, 2, "ZQ0002B");
        await SubmitOkAsync(s.Clerk, other);
        Assert.False((bool)(await AssertListAndStateAgreeAsync(s.Clerk, a1.EncounterId))["sameDayVisitSubmittedElsewhere"]!);
        Assert.False((bool)(await AssertListAndStateAgreeAsync(s.Clerk, a2.EncounterId))["sameDayVisitSubmittedElsewhere"]!);

        // 同じ患者の別の診療科の送信は、印にならない
        var diabetes = await FinalizedVisitAsync(s, 1, "ZQ0001A", s.Diabetes, existingPatientId: a1.PatientId, existingZeroNumber: a1.ZeroNumber);
        await SubmitOkAsync(s.Clerk, diabetes);
        Assert.False((bool)(await AssertListAndStateAgreeAsync(s.Clerk, a1.EncounterId))["sameDayVisitSubmittedElsewhere"]!);
        Assert.False((bool)(await AssertListAndStateAgreeAsync(s.Clerk, a2.EncounterId))["sameDayVisitSubmittedElsewhere"]!);

        // 内科の1つ目を送ると、2つ目だけに印が立つ
        await SubmitOkAsync(s.Clerk, a1);
        Assert.True((bool)(await AssertListAndStateAgreeAsync(s.Clerk, a2.EncounterId))["sameDayVisitSubmittedElsewhere"]!);
        Assert.False((bool)(await AssertListAndStateAgreeAsync(s.Clerk, a1.EncounterId))["sameDayVisitSubmittedElsewhere"]!);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task B04b_two_encounters_of_the_same_day_and_department_sent_at_the_same_time_give_one_submission_and_one_409_and_one_visit_at_the_mock()
    {
        var s = await SetUpReceptionAsync();
        var first = await FinalizedVisitAsync(s, 1, Unusual);
        var second = await FinalizedVisitAsync(s, 1, Unusual, existingPatientId: first.PatientId, existingZeroNumber: first.ZeroNumber, sameDayReason: "架空の理由：再度受付");
        var (clerk2, _) = await LoginStaffAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);

        var results = await Task.WhenAll(
            SubmitAsync(s.Clerk, first.EncounterId, first.PatientId),
            SubmitAsync(clerk2, second.EncounterId, second.PatientId));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        var refused = Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(Problem("same-day-visit-already-submitted"), await ProblemTypeAsync(refused));
        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("billing_link", StringComparison.OrdinalIgnoreCase) && l.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)); // 一意の索引の違反をエラーのログに出さない（6.0）
    }

    // ======================= B-10：送り直し・照会の拒否の符号 =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task B10_REQ503_3_refused_inquiries_and_resends_give_the_codes_of_the_table_return_the_current_state_and_add_no_attempt()
    {
        var s = await SetUpReceptionAsync();

        // accepted：照会は不要、送り直しは済み
        var accepted = await FinalizedVisitAsync(s, 1, "ZQ0001X");
        var acceptedState = await SubmitOkAsync(s.Clerk, accepted);
        // rejected：照会は不要（送り直しはできる）
        var rejected = await FinalizedVisitAsync(s, 2, "99003");
        var rejectedState = await SubmitOkAsync(s.Clerk, rejected);
        // not_submitted（前回届かなかった）：照会は不要
        var notDelivered = await FinalizedVisitAsync(s, 3, "99004");
        var notDeliveredState = await SubmitOkAsync(s.Clerk, notDelivered);
        // unknown：送り直しは照会が先
        var unknown = await FinalizedVisitAsync(s, 4, "99006");
        var unknownState = await SubmitOkAsync(s.Clerk, unknown);
        var attempts = await AttemptsAsync(s.Tenant);

        static async Task AssertRefusedAsync(HttpResponseMessage response, string code, string expectedStatus)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(Problem(code), await ProblemTypeAsync(response));
            Assert.Equal(expectedStatus, Status(StateOf((await JsonOf(response))!))); // どれも今の状態を本文に入れる
        }

        await AssertRefusedAsync(await InquireAsync(s.Clerk, SubmissionIdOf(acceptedState), accepted.PatientId, accepted.EncounterId), "inquiry-not-needed", "accepted");
        await AssertRefusedAsync(await ResendAsync(s.Clerk, SubmissionIdOf(acceptedState), accepted.PatientId, accepted.EncounterId), "already-accepted", "accepted");
        await AssertRefusedAsync(await InquireAsync(s.Clerk, SubmissionIdOf(rejectedState), rejected.PatientId, rejected.EncounterId), "inquiry-not-needed", "rejected");
        await AssertRefusedAsync(await InquireAsync(s.Clerk, SubmissionIdOf(notDeliveredState), notDelivered.PatientId, notDelivered.EncounterId), "inquiry-not-needed", "not_submitted");
        await AssertRefusedAsync(await ResendAsync(s.Clerk, SubmissionIdOf(unknownState), unknown.PatientId, unknown.EncounterId), "inquiry-required", "unknown");

        Assert.Equal(attempts, await AttemptsAsync(s.Tenant)); // 拒否で試行は増えない
        Assert.Equal(attempts, await ResultsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task B10_while_a_send_is_in_flight_an_inquiry_and_a_resend_are_409_submission_in_progress_and_the_attempt_is_not_duplicated()
    {
        // 99010 は、取り消しの合図まで応答しない（記憶に残さない）。上限の間「送信中」（6.4）
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99010");
        var mock = Mock();
        var sending = SubmitAsync(s.Clerk.CopyCookies(), v.EncounterId, v.PatientId); // 別の入れ物（Cookie の入れ物を共有して同時に書かない）
        await WaitUntilAsync(() => mock.PendingCalls(s.Tenant.Id) == 1, "送信が相手で止まる");

        var state = (await GetBillingOkAsync(s.Clerk, v.EncounterId))["state"]!;
        Assert.Equal("sending", Status(state));
        var inquire = await InquireAsync(s.Clerk, SubmissionIdOf(state), v.PatientId, v.EncounterId);
        var resend = await ResendAsync(s.Clerk, SubmissionIdOf(state), v.PatientId, v.EncounterId);

        foreach (var response in new[] { inquire, resend })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(Problem("submission-in-progress"), await ProblemTypeAsync(response));
            Assert.Equal("sending", Status(StateOf((await JsonOf(response))!)));
        }

        Assert.Equal(1, await AttemptsAsync(s.Tenant));
        Assert.Equal(HttpStatusCode.OK, (await sending).StatusCode);
    }

    // ======================= B-11：二度押し・同時・鍵の使い回し（REQ-503 の5） =======================

    [Fact]
    [Trait("Req", "REQ-501-3")]
    [Trait("Req", "REQ-503-5")]
    public async Task REQ501_3_the_same_idempotency_key_returns_the_same_state_without_a_second_submission_and_a_different_key_or_encounter_is_409()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99003"); // 拒否（送り直せる状態）
        var other = await FinalizedVisitAsync(s, 2, "ZQ2222B");
        var key = Guid.NewGuid();

        var first = await SubmitOkAsync(s.Clerk, v, key);
        var again = await SubmitOkAsync(s.Clerk, v, key); // 二度押し

        Assert.Equal(SubmissionIdOf(first), SubmissionIdOf(again));
        Assert.Equal("rejected", Status(again));
        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
        Assert.Equal(1, await AttemptsAsync(s.Tenant));

        var different = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId); // 同じ受付に違う鍵
        Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);
        Assert.Equal(Problem("already-submitted"), await ProblemTypeAsync(different));
        Assert.Equal("rejected", Status(StateOf((await JsonOf(different))!)));

        var reused = await SubmitAsync(s.Clerk, other.EncounterId, other.PatientId, key); // 同じ鍵を別の受付に
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(Problem("idempotency-key-reused"), await ProblemTypeAsync(reused));
        Assert.DoesNotContain(SubmissionIdOf(first), await reused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 1回目の結果を返さない

        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
        Assert.Equal(1, await AttemptsAsync(s.Tenant));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task B11_two_clerks_sending_the_same_encounter_at_the_same_time_give_one_submission_and_one_visit_at_the_mock()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, Unusual);
        var (clerk2, _) = await LoginStaffAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var sameKey = Guid.NewGuid();

        // 違う鍵：1人は 200、もう1人は 409 already-submitted
        var different = await Task.WhenAll(SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), SubmitAsync(clerk2, v.EncounterId, v.PatientId));
        Assert.Single(different, r => r.StatusCode == HttpStatusCode.OK);
        var refused = Assert.Single(different, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(Problem("already-submitted"), await ProblemTypeAsync(refused));
        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
        Assert.Equal(1, await AttemptsAsync(s.Tenant));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));

        // 同じ鍵の二度押し（同時）：別の受付で、両方が 200 で同じ送信
        var w = await FinalizedVisitAsync(s, 2, "ZQ2222B");
        var same = await Task.WhenAll(SubmitAsync(s.Clerk, w.EncounterId, w.PatientId, sameKey), SubmitAsync(clerk2, w.EncounterId, w.PatientId, sameKey));
        Assert.All(same, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(SubmissionIdOf(StateOf((await JsonOf(same[0]))!)), SubmissionIdOf(StateOf((await JsonOf(same[1]))!)));
        Assert.Equal(2, await SubmissionsAsync(s.Tenant));
        Assert.Equal(2, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task B11_the_same_attempt_key_sent_twice_at_the_same_time_gives_one_attempt_and_the_same_state()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99001");
        var sent = await SubmitOkAsync(s.Clerk, v);
        var submissionId = SubmissionIdOf(sent);
        var (clerk2, _) = await LoginStaffAsync(s.Tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var key = Guid.NewGuid();

        var both = await Task.WhenAll(
            InquireAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId, key),
            InquireAsync(clerk2, submissionId, v.PatientId, v.EncounterId, key));

        Assert.All(both, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var states = new[] { StateOf((await JsonOf(both[0]))!), StateOf((await JsonOf(both[1]))!) };
        Assert.All(states, st => Assert.Equal("accepted", Status(st)));
        Assert.Equal(2, await AttemptsAsync(s.Tenant)); // 送信1 + 照会1。照会が2つにならない
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task B11_the_same_attempt_key_again_returns_the_current_state_for_the_same_kind_and_409_attempt_key_reused_for_another_kind()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99003"); // 拒否 → 送り直し（試行2は send）
        var submitKey = Guid.NewGuid();
        var first = await SubmitOkAsync(s.Clerk, v, submitKey);
        var submissionId = SubmissionIdOf(first);
        var resendKey = Guid.NewGuid();

        var resent = await ResendOkAsync(s.Clerk, v, submissionId, resendKey); // 試行2
        var resentAgain = await ResendOkAsync(s.Clerk, v, submissionId, resendKey); // 同じ鍵の二度押し：試行2の今の状態を返す
        Assert.Equal("rejected", Status(resent));
        Assert.Equal("rejected", Status(resentAgain));
        Assert.Equal(2, await AttemptsAsync(s.Tenant));

        // 送り直しの鍵を、照会に使い回す（種類が違う）
        var inquiryWithResendKey = await InquireAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId, resendKey);
        Assert.Equal(HttpStatusCode.Conflict, inquiryWithResendKey.StatusCode);
        Assert.Equal(Problem("attempt-key-reused"), await ProblemTypeAsync(inquiryWithResendKey));

        // 送信の idempotencyKey（試行1の鍵。6.1）を、送り直しに使い回す：試行1は送り直しではないので 409（今の状態を返して何もしない形にはしない）
        var resendWithSubmitKey = await ResendAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId, submitKey);
        Assert.Equal(HttpStatusCode.Conflict, resendWithSubmitKey.StatusCode);
        Assert.Equal(Problem("attempt-key-reused"), await ProblemTypeAsync(resendWithSubmitKey));
        Assert.Equal(2, await AttemptsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task B11_an_inquiry_key_used_for_a_resend_and_the_send_key_used_for_an_inquiry_are_409_attempt_key_reused_and_the_same_inquiry_key_is_idempotent()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99002"); // 不明 → 照会で未送信（送り直せる）
        var submitKey = Guid.NewGuid();
        var sent = await SubmitOkAsync(s.Clerk, v, submitKey);
        var submissionId = SubmissionIdOf(sent);

        // 送信の idempotencyKey を照会の attemptKey に使い回す：試行1は照会ではないので 409
        var withSubmitKey = await InquireAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId, submitKey);
        Assert.Equal(HttpStatusCode.Conflict, withSubmitKey.StatusCode);
        Assert.Equal(Problem("attempt-key-reused"), await ProblemTypeAsync(withSubmitKey));
        Assert.Equal(1, await AttemptsAsync(s.Tenant));

        var inquiryKey = Guid.NewGuid();
        var notFound = await InquireOkAsync(s.Clerk, v, submissionId, inquiryKey);
        var notFoundAgain = await InquireOkAsync(s.Clerk, v, submissionId, inquiryKey); // 同じ鍵：今の状態を 200 で返す（試行は増えない）
        Assert.Equal("not_submitted", Status(notFound));
        Assert.Equal("not_submitted", Status(notFoundAgain));
        Assert.Equal(2, await AttemptsAsync(s.Tenant));

        // 照会の鍵を送り直しに使い回す：種類が違うので 409
        var resendWithInquiryKey = await ResendAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId, inquiryKey);
        Assert.Equal(HttpStatusCode.Conflict, resendWithInquiryKey.StatusCode);
        Assert.Equal(Problem("attempt-key-reused"), await ProblemTypeAsync(resendWithInquiryKey));
        Assert.Equal(2, await AttemptsAsync(s.Tenant));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
    }

    // ======================= 別の患者・別の受付のまま送る（record-context-mismatch） =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task REQ501_a_screen_left_on_another_patient_cannot_submit_inquire_or_resend_409_record_context_mismatch_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var a = await FinalizedVisitAsync(s, 1, "99003");
        var b = await FinalizedVisitAsync(s, 2, "ZQ2222B");
        var sent = await SubmitOkAsync(s.Clerk, a);
        var submissionId = SubmissionIdOf(sent);
        var attempts = await AttemptsAsync(s.Tenant);

        var submitWrongPatient = await SubmitAsync(s.Clerk, b.EncounterId, a.PatientId); // B の受付に A の患者
        var inquireWrongPatient = await InquireAsync(s.Clerk, submissionId, b.PatientId, a.EncounterId);
        var inquireWrongEncounter = await InquireAsync(s.Clerk, submissionId, a.PatientId, b.EncounterId);
        var resendWrongPatient = await ResendAsync(s.Clerk, submissionId, b.PatientId, a.EncounterId);
        var resendWrongEncounter = await ResendAsync(s.Clerk, submissionId, a.PatientId, b.EncounterId);

        foreach (var response in new[] { submitWrongPatient, inquireWrongPatient, inquireWrongEncounter, resendWrongPatient, resendWrongEncounter })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(Problem("record-context-mismatch"), await ProblemTypeAsync(response));
            var text = await response.Content.ReadAsStringAsync(Ct);
            IdentifierNoise.AssertNumberNotShown(a.ZeroNumber, text); // 実際に属する患者の情報を返さない（日付・traceId と重なっても落ちない。#705）
        }

        Assert.Equal(attempts, await AttemptsAsync(s.Tenant));
        Assert.Equal(1, await SubmissionsAsync(s.Tenant));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
    }

    // ======================= REQ-703：別の医療機関 =======================

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_another_clinics_clerk_cannot_link_submit_inquire_resend_or_read_and_the_answer_equals_that_of_a_nonexistent_id()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var va = await FinalizedVisitAsync(a, 1, "99003");
        var sentA = await SubmitOkAsync(a.Clerk, va);
        var submissionA = SubmissionIdOf(sentA);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var missing = Guid.NewGuid().ToString();
        var attempts = await AttemptsAsync(a.Tenant);

        static async Task<(HttpStatusCode, string)> Shape(Task<HttpResponseMessage> call)
        {
            var response = await call;
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        async Task AssertSameAsMissingAsync(Task<HttpResponseMessage> real, Task<HttpResponseMessage> absent, string realId)
        {
            var (status, body) = await Shape(real);
            var (missingStatus, missingBody) = await Shape(absent);
            Assert.Equal(HttpStatusCode.NotFound, status);
            Assert.Equal(missingStatus, status);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
                missingBody.Replace(missing, "X", StringComparison.Ordinal), body.Replace(realId, "X", StringComparison.Ordinal)));
        }

        await AssertSameAsMissingAsync(SubmitAsync(b.Clerk, va.EncounterId, va.PatientId), SubmitAsync(b.Clerk, missing, va.PatientId), va.EncounterId);
        await AssertSameAsMissingAsync(GetBillingAsync(b.Clerk, va.EncounterId), GetBillingAsync(b.Clerk, missing), va.EncounterId);
        await AssertSameAsMissingAsync(InquireAsync(b.Clerk, submissionA, va.PatientId, va.EncounterId), InquireAsync(b.Clerk, missing, va.PatientId, va.EncounterId), submissionA);
        await AssertSameAsMissingAsync(ResendAsync(b.Clerk, submissionA, va.PatientId, va.EncounterId), ResendAsync(b.Clerk, missing, va.PatientId, va.EncounterId), submissionA);
        await AssertSameAsMissingAsync(LinkReceiptAsync(b.Clerk, va.PatientId, "ZQ0001Y", va.ZeroNumber), LinkReceiptAsync(b.Clerk, missing, "ZQ0001Y", va.ZeroNumber), va.PatientId);
        await AssertSameAsMissingAsync(b.Clerk.GetAsync($"/api/patients/{va.PatientId}/receipt-system-link"), b.Clerk.GetAsync($"/api/patients/{missing}/receipt-system-link"), va.PatientId);

        Assert.Equal(attempts, await AttemptsAsync(a.Tenant));
        Assert.Equal(0, await SubmissionsAsync(b.Tenant));
        Assert.Equal(0, await CountAsync("patient_link", b.Tenant));
        Assert.Equal(1, await CountAsync("patient_link", a.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_the_same_external_number_in_two_clinics_is_two_separate_patients_at_the_mock_and_each_clinic_sees_only_its_own()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var va = await FinalizedVisitAsync(a, 1, Unusual); // 医療機関の中では一人にしか付けられないが、別の医療機関なら同じ番号を使える
        var vb = await FinalizedVisitAsync(b, 1, Unusual);

        await SubmitOkAsync(a.Clerk, va);
        await SubmitOkAsync(b.Clerk, vb);

        var mock = Mock();
        var receivedA = Assert.Single(mock.Received(a.Tenant.Id));
        var receivedB = Assert.Single(mock.Received(b.Tenant.Id));
        Assert.Contains(va.EncounterId, receivedA);
        Assert.DoesNotContain(vb.EncounterId, receivedA);
        Assert.Contains(vb.EncounterId, receivedB);
        Assert.DoesNotContain(va.EncounterId, receivedB);
        // 同じ番号・同じ日・同じ診療科でも、相手の記憶は医療機関ごと：二重登録の疑い（不明）にならず、どちらも受理
        Assert.Equal("accepted", Status(await AssertListAndStateAgreeAsync(a.Clerk, va.EncounterId)));
        Assert.Equal("accepted", Status(await AssertListAndStateAgreeAsync(b.Clerk, vb.EncounterId)));
        Assert.DoesNotContain(vb.EncounterId, await (await GetBillingAsync(a.Clerk, va.EncounterId)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    // ======================= REQ-702：監査 =======================

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Req", "REQ-501-4")]
    public async Task REQ501_4_each_attempt_leaves_a_started_and_a_finished_audit_record_with_the_patient_and_no_number_or_content()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99002"); // 送信 → 照会 → 送り直し の3試行
        var sent = await SubmitOkAsync(s.Clerk, v);
        await InquireOkAsync(s.Clerk, v, SubmissionIdOf(sent));
        await ResendOkAsync(s.Clerk, v, SubmissionIdOf(sent));

        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.patient_linked", v.PatientId));
        Assert.Equal(3, await CountAuditAsync(s.Tenant, "billing_link.attempt_started", v.PatientId)); // 患者IDは行の値から
        Assert.Equal(3, await CountAuditAsync(s.Tenant, "billing_link.attempt_finished", v.PatientId));
        Assert.False(await AuditRowsContainAsync(s.Tenant, "99002"), "監査ログにレセコンの患者番号を入れない（REQ-704 の2）");
        Assert.False(await AuditRowsContainAsync(s.Tenant, "咳が続く"), "監査ログに記録の中身を入れない");
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Req", "REQ-501-4")]
    public async Task REQ501_4_a_refused_submission_leaves_no_started_audit_record_because_no_attempt_was_made()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, Unusual, link: false);

        Assert.Equal(HttpStatusCode.Conflict, (await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId)).StatusCode);

        Assert.Equal(0, await CountAuditAsync(s.Tenant, "billing_link.attempt_started", v.PatientId));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "billing_link.attempt_finished", v.PatientId));
    }

    // ======================= REQ-501 の4：台帳は追記だけで、試行ごとに番号・日時・結果が残る（REQ-503 の6） =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Req", "REQ-503-6")]
    public async Task REQ503_6_the_ledger_lists_every_attempt_with_number_kind_times_result_code_and_unknown_cause_in_order()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99002");
        var sent = await SubmitOkAsync(s.Clerk, v);
        await InquireOkAsync(s.Clerk, v, SubmissionIdOf(sent));
        await ResendOkAsync(s.Clerk, v, SubmissionIdOf(sent));

        var ledger = await GetBillingOkAsync(s.Clerk, v.EncounterId);
        var attempts = ledger["attempts"]!.AsArray();

        Assert.Equal(3, attempts.Count);
        Assert.Equal(AttemptNumbers, attempts.Select(a => (int)a!["attemptNumber"]!).ToArray());
        Assert.Equal(ModesAfterResend, attempts.Select(a => (string)a!["mode"]!).ToArray());
        Assert.Equal(OutcomesAfterResend, attempts.Select(a => (string)a!["outcome"]!).ToArray());
        Assert.Equal("timeout", (string)attempts[0]!["unknownCause"]!);
        Assert.Null(attempts[1]!["unknownCause"]); // 不明以外は null
        Assert.All(attempts, a =>
        {
            Assert.NotNull(a!["startedAt"]);
            Assert.NotNull(a["finishedAt"]);
            Assert.True(a["finishedAt"]!.GetValue<DateTimeOffset>() >= a["startedAt"]!.GetValue<DateTimeOffset>());
        });
        Assert.Equal(SubmissionIdOf(sent), (string)attempts[0]!["submissionId"]!);
        Assert.Equal("accepted", Status(ledger["state"]!));
    }
}
