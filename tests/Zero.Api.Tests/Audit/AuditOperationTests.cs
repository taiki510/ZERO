using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Audit;

/// <summary>
/// 業務の操作の記録（REQ-704 の1・2・5、REQ-702 の1・2、NFR-016 の2・3・4）。実装前の受入試験（Status=Pending）。
/// 患者・受付・記録のモジュールはまだ無いので、監査を使う探り口（AuditTestBase.MapAuditProbes。契約はそこに書いた）を通して確かめる。
/// 実装担当は、接ぎ目 MapAuditProbes と RegisterAppointmentAsync を埋める。
/// </summary>
[Trait(PendingMark.Status, PendingMark.Value)]
public sealed class AuditOperationTests : AuditTestBase
{
    protected override bool UsesAuditProbes => true;

    // ---- REQ-704 の1・NFR-016 の2：業務の操作が、操作した職員・日時・医療機関・対象の患者ID・操作の種類・成否で残る ----

    [Theory]
    [Trait("Req", "REQ-704-1")]
    [MemberData(nameof(BusinessOperationCases))]
    public async Task Req704_1_Business_operation_is_recorded_with_staff_time_tenant_patient_target_action_and_outcome(string action)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, staff) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);
        var purpose = action is "output.printed" or "data.exported" ? "referral" : null;

        using var response = await ProbeWriteAsync(physician, action, PatientP1, purpose);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var entry = Assert.Single(await EntriesOfActionAsync(tenant, action));
        Assert.Equal("audit", entry.Kind);
        Assert.Equal(tenant.Id, entry.TenantId);
        Assert.Equal("staff", entry.Fields.ActorKind);
        Assert.Equal(await UserGuidAsync(staff.User.UserId), entry.Fields.Actor);
        Assert.Equal(PatientP1, entry.Fields.Patient);
        Assert.Equal("record", entry.Fields.TargetType);
        Assert.Equal(Guid.Parse("a1000000-0000-4000-8000-0000000000a1"), entry.Fields.Target);
        Assert.Equal("succeeded", entry.Fields.Outcome);
        var databaseNow = await ScalarAdminAsync<DateTimeOffset>("SELECT clock_timestamp()");
        Assert.InRange((databaseNow - entry.Fields.At).TotalSeconds, 0, 120);
    }

    public static IEnumerable<TheoryDataRow<string>> BusinessOperationCases() =>
        AuditActions.BusinessOperations.Select(a => new TheoryDataRow<string>(a));

    [Fact]
    [Trait("Req", "NFR-016-2")]
    public async Task Nfr016_2_Opening_a_patient_is_recorded_like_a_write_with_user_patient_target_action_and_time()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, staff) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);
        await RegisterAppointmentAsync(tenant, PatientP1, DateOnly.FromDateTime(DateTime.UtcNow));

        using var response = await physician.GetAsync(AuditApi.ProbeView(PatientP1));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var entry = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.PatientViewed));
        Assert.Equal(await UserGuidAsync(staff.User.UserId), entry.Fields.Actor);
        Assert.Equal(PatientP1, entry.Fields.Patient);
        Assert.Equal("succeeded", entry.Fields.Outcome);
    }

    // ---- REQ-704 の2：記録の本文や検査値などの患者情報の中身を入れない（対象のIDだけ） ----

    [Fact]
    [Trait("Req", "REQ-704-2")]
    public async Task Req704_2_Audit_records_and_search_results_contain_ids_only_and_no_patient_information()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);
        var (admin, _) = await LoggedInAdminAsync(tenant);
        await RegisterAppointmentAsync(tenant, PatientP1, DateOnly.FromDateTime(DateTime.UtcNow));
        using (await ProbeWriteAsync(physician, "record.confirmed", PatientP1))
        {
        }

        using (await physician.GetAsync(AuditApi.ProbeView(PatientP1)))
        {
        }

        var all = await ReadEntriesAsync(tenant);
        Assert.NotEmpty(all);
        Assert.DoesNotContain(all, e => e.RowText.Contains(FictionalPatientName, StringComparison.Ordinal));
        Assert.DoesNotContain(all, e => e.RowText.Contains(FictionalPatientNameForView, StringComparison.Ordinal));
        Assert.DoesNotContain(all, e => e.RowText.Contains("試験 花子", StringComparison.Ordinal));

        using var search = await admin.GetAsync(AuditApi.Search + Query(("patientId", PatientP1.ToString())));
        var text = await BodyTextAsync(search);
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        Assert.DoesNotContain(FictionalPatientName, text, StringComparison.Ordinal);
        Assert.DoesNotContain(FictionalPatientNameForView, text, StringComparison.Ordinal);
    }

    // ---- REQ-704 の1：成否（拒否・失敗も残る） ----

    [Fact]
    [Trait("Req", "REQ-704-1")]
    public async Task Req704_1_Operation_refused_by_authorization_is_recorded_with_outcome_denied_and_never_as_succeeded()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (clerk, _) = await LoggedInAsync(tenant, "test-clerk-01", Role.Clerk);

        using var response = await CallAsync(clerk, "order.confirm");
        await AssertForbiddenAsync(response, "医事職員の order.confirm");

        Assert.All(await ReadEntriesAsync(tenant, "audit"), e => Assert.NotEqual("succeeded", e.Fields.Outcome));
        Assert.Contains(await ReadEntriesAsync(tenant, "audit"), e => e.Fields.Outcome == "denied");
    }

    // ---- REQ-704 の5：出力の目的が残る ----

    [Theory]
    [Trait("Req", "REQ-704-5")]
    [InlineData("disclosure_request")]
    [InlineData("referral")]
    [InlineData("other")]
    public async Task Req704_5_Output_records_the_purpose(string purpose)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);

        using var response = await ProbeWriteAsync(physician, "output.printed", PatientP1, purpose);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var entry = Assert.Single(await EntriesOfActionAsync(tenant, "output.printed"));
        Assert.Equal(purpose, entry.Fields.Purpose);
    }

    [Theory]
    [Trait("Req", "REQ-704-5")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("自由記述の目的（試験）")]
    public async Task Req704_5_Output_without_a_valid_purpose_is_rejected_and_not_recorded_as_succeeded(string? purpose)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);

        using var response = await ProbeWriteAsync(physician, "output.printed", PatientP1, purpose);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(await EntriesOfActionAsync(tenant, "output.printed"), e => e.Fields.Outcome == "succeeded");
    }

    // ---- REQ-702 の1・2：担当外（受付のない）患者を開いた記録 ----

    [Fact]
    [Trait("Req", "REQ-702-1")]
    public async Task Req702_1_Patient_with_an_appointment_today_opens_normally()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (nurse, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);
        await RegisterAppointmentAsync(tenant, PatientP1, DateOnly.FromDateTime(DateTime.UtcNow));

        using var response = await nurse.GetAsync(AuditApi.ProbeView(PatientP1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(FictionalPatientNameForView, await BodyTextAsync(response), StringComparison.Ordinal);
        Assert.Empty(await EntriesOfActionAsync(tenant, AuditActions.PatientViewedWithoutAppointment)); // 受付がある患者は、受付なしの記録にならない
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    public async Task Req702_2_Opening_a_patient_without_an_appointment_records_staff_time_and_patient()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (nurse, staff) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var response = await nurse.GetAsync(AuditApi.ProbeView(PatientP2)); // 理由を選ばせない設定（既定）では、理由なしで開ける

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.PatientViewedWithoutAppointment));
        Assert.Equal(await UserGuidAsync(staff.User.UserId), entry.Fields.Actor);
        Assert.Equal(PatientP2, entry.Fields.Patient);
        Assert.Null(entry.Fields.AccessReason);
        var databaseNow = await ScalarAdminAsync<DateTimeOffset>("SELECT clock_timestamp()");
        Assert.InRange((databaseNow - entry.Fields.At).TotalSeconds, 0, 120);
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    public async Task Req702_2_When_the_tenant_requires_a_reason_opening_without_a_reason_is_refused_and_with_a_reason_is_recorded()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);
        using (var set = await PutSettingAsync(admin, AuditApi.AccessReasonRequiredSetting, true))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        var (nurse, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var without = await nurse.GetAsync(AuditApi.ProbeView(PatientP2));
        Assert.True(without.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden);
        Assert.DoesNotContain(FictionalPatientNameForView, await BodyTextAsync(without), StringComparison.Ordinal); // 理由がなければ患者情報を返さない

        using var with = await nurse.GetAsync(AuditApi.ProbeView(PatientP2, "emergency_contact"));
        Assert.Equal(HttpStatusCode.OK, with.StatusCode);
        var entry = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.PatientViewedWithoutAppointment), e => e.Fields.Outcome == "succeeded");
        Assert.Equal("emergency_contact", entry.Fields.AccessReason);
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    public async Task Req702_2_A_free_text_reason_is_rejected()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (nurse, _) = await LoggedInAsync(tenant, "test-nurse-01", Role.Nurse);

        using var response = await nurse.GetAsync(AuditApi.ProbeView(PatientP2, "試験 花子の件で（自由記述）"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); // 理由は符号の一覧から選ぶ（設計メモ 3.1）
        Assert.DoesNotContain(await ReadEntriesAsync(tenant), e => e.RowText.Contains("試験 花子", StringComparison.Ordinal));
    }

    // ---- NFR-016 の3：閲覧も、記録できなければ患者情報を返さない ----

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr016_3_Patient_data_is_not_returned_when_view_audit_fails()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);
        await RegisterAppointmentAsync(tenant, PatientP1, DateOnly.FromDateTime(DateTime.UtcNow));
        await RevokeAppInsertOnAuditAsync();

        using var response = await physician.GetAsync(AuditApi.ProbeView(PatientP1));
        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain(FictionalPatientNameForView, text, StringComparison.Ordinal); // 逐次送信で本文の一部が先に出ていない
        Assert.DoesNotContain(PatientP1.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr016_3_Lock_timeout_on_a_view_returns_503_without_patient_data()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);
        await RegisterAppointmentAsync(tenant, PatientP1, DateOnly.FromDateTime(DateTime.UtcNow));
        await using var holder = await OpenAdminAsync();
        await using var transaction = await holder.BeginTransactionAsync(Ct);
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@k1, @k2)", holder, transaction))
        {
            lockCommand.Parameters.AddWithValue("k1", ReferenceChain.LockKey1("audit"));
            lockCommand.Parameters.AddWithValue("k2", ReferenceChain.LockKey2(tenant.Id));
            await lockCommand.ExecuteNonQueryAsync(Ct);
        }

        using var response = await physician.GetAsync(AuditApi.ProbeView(PatientP1));
        var text = await BodyTextAsync(response);
        await transaction.RollbackAsync(Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain(FictionalPatientNameForView, text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr016_3_Commit_outcome_unknown_is_reported_distinctly_from_a_rollback_or_a_plain_503()
    {
        // #86 への申し送り（PR #104 のレビュー）：COMMIT を送った後に接続が切れた場合を、取り消しとは扱わない（設計メモ 7節）
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);

        using var unknown = await CallWriteProbeWithDisconnectAfterCommitAsync(physician, "record.confirmed", new { patientId = PatientP1 });
        var unknownType = (await JsonOf(unknown))?["type"]?.GetValue<string>();

        Assert.True((int)unknown.StatusCode >= 500);
        Assert.False(string.IsNullOrEmpty(unknownType), "問題の種類（type）がない");

        // 通常の 503（ロック待ちの時間切れ）の種類と違うこと
        await using var holder = await OpenAdminAsync();
        await using var transaction = await holder.BeginTransactionAsync(Ct);
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@k1, @k2)", holder, transaction))
        {
            lockCommand.Parameters.AddWithValue("k1", ReferenceChain.LockKey1("audit"));
            lockCommand.Parameters.AddWithValue("k2", ReferenceChain.LockKey2(tenant.Id));
            await lockCommand.ExecuteNonQueryAsync(Ct);
        }

        using var timedOut = await ProbeWriteAsync(physician, "record.confirmed", PatientP1);
        await transaction.RollbackAsync(Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        Assert.NotEqual((await JsonOf(timedOut))?["type"]?.GetValue<string>(), unknownType);
    }

    // ---- NFR-016 の4：アプリの通常のログに患者情報を出さない ----

    [Fact]
    [Trait("Req", "NFR-016-4")]
    public async Task Nfr016_4_Application_log_does_not_contain_patient_information_even_when_audit_fails()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (physician, _) = await LoggedInAsync(tenant, "test-physician-01", Role.Physician);
        await RegisterAppointmentAsync(tenant, PatientP1, DateOnly.FromDateTime(DateTime.UtcNow));
        using (await physician.GetAsync(AuditApi.ProbeView(PatientP1)))
        {
        }

        using (await ProbeWriteAsync(physician, "record.confirmed", PatientP1))
        {
        }

        await RevokeAppInsertOnAuditAsync(); // 失敗の経路のログ（設計メモ 7節の「監査の書き込みに失敗」）も確かめる
        using (await physician.GetAsync(AuditApi.ProbeView(PatientP1)))
        {
        }

        using (await ProbeWriteAsync(physician, "record.confirmed", PatientP1))
        {
        }

        var log = string.Join('\n', Logs.Lines);
        Assert.DoesNotContain(FictionalPatientName, log, StringComparison.Ordinal);
        Assert.DoesNotContain(FictionalPatientNameForView, log, StringComparison.Ordinal);
        Assert.DoesNotContain(PatientP1.ToString(), log, StringComparison.OrdinalIgnoreCase); // 患者IDも出さない
    }
}
