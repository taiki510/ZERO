using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Authorization;
using Zero.Modules.BillingLink;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #432（BL-6）の実装の PR で足した試験：受入テストの PR #481 のレビュー（コード・セキュリティ・臨床安全）の必須と推奨に当たるもの。
/// 並び：持ち主が receipt_system の主な流れと取り残し（HZ-123）→ 中途データ（HZ-111、12.5）→ 照合した職員・日時 → 未ログイン・形の誤った ID →
/// 記録・指示を開く → 応答の途切れた送信と encounter_already_linked の相手 → ログ。
/// 期待の種類は設計メモ 13.3 の表（billing-link-m3.md）で決めた値で見る。
/// </summary>
public sealed class Issue432ReviewFollowUpTests : Issue432Base
{
    private static string[] Reasons(JsonNode? item) =>
        (item?["reasons"] as JsonArray)?.Select(x => (string)x!).ToArray() ?? throw new Xunit.Sdk.XunitException($"行に reasons がない：{item?.ToJsonString()}");

    // ======================= 持ち主が receipt_system（コードの必須1、臨床安全の必須1、セキュリティの必須1。HZ-123） =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_in_a_receipt_system_clinic_a_linked_live_visit_is_a_match_and_is_not_also_receipt_only()
    {
        var r = await Ready431Async(ReceiptSystemOwner, prescriptions: _ => []);

        var run = await RunOkAsync(r.S.Clerk, r.R.Today);

        var item = ItemOfEncounter(run, r.EncounterId);
        Assert.Equal("match", KindOf(item!));
        Assert.Equal("linked", (string?)item!["zeroVisitState"]);
        Assert.Null((string?)item["submissionId"]); // receipt_system は送信がない
        Assert.DoesNotContain(ItemsOf(run), i => KindOf(i!) == "receipt_only");
        Assert.Single(ItemsOf(run));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-123")]
    public async Task AC2_in_a_receipt_system_clinic_a_linked_visit_cancelled_at_the_receipt_system_is_a_mismatch_and_not_receipt_only()
    {
        var r = await Ready431Async(ReceiptSystemOwner, prescriptions: _ => []);
        Means().CancelReceiptSide(r.S.Tenant.Id, await VisitRefOfAsync(r));

        var run = await RunOkAsync(r.S.Clerk, r.R.Today);

        var item = ItemOfEncounter(run, r.EncounterId);
        Assert.Equal("mismatch", KindOf(item!));
        Assert.Equal(["receipt_visit_missing"], Reasons(item));
        Assert.Single(ItemsOf(run));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-123")]
    public async Task HZ123_a_zero_encounter_cancelled_while_the_receipt_visit_is_alive_is_never_a_match_even_after_recording_cancelled_at_receipt()
    {
        // receipt_system で、別の患者の受付を結び付けたと気づいて ZERO の受付を取り消し、レセコンの側の取消を忘れた（12.9、HZ-123）
        var r = await Ready431Async(ReceiptSystemOwner, prescriptions: _ => []);
        await VoidRecordAsync(r, r.RecordVersionId);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由：別の患者で受け付けた")).StatusCode);

        var run = await RunOkAsync(r.S.Clerk, r.R.Today);

        var item = ItemOfEncounter(run, r.EncounterId);
        Assert.Equal("mismatch", KindOf(item!));
        Assert.Contains("zero_encounter_cancelled", Reasons(item));
        Assert.True(item!["zeroEncounterCancelled"]!.GetValue<bool>());
        Assert.DoesNotContain(ItemsOf(run), i => KindOf(i!) == "receipt_only"); // 同じレセコンの受付を2行に出さない

        // 「レセコンで取り消した」と記録しても、レセコンの一覧に受付が残っていれば一致にしない（12.5 の最後の項と同じ考え）
        var recorded = await ResolveAsync(r.S.Clerk, r.EncounterId, r.PatientId, "receipt_visit_cancelled_at_receipt", null);
        Assert.True(recorded.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"記録が {(int)recorded.StatusCode}");
        Assert.Equal("mismatch", KindOf(ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId)!));

        // レセコンの側でも取り消すと、両方で取り消した受付として一致になる（対照）
        Means().CancelReceiptSide(r.S.Tenant.Id, await VisitRefOfAsync(r));
        var after = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);
        Assert.Equal("match", KindOf(after!));
        Assert.True(after!["zeroEncounterCancelled"]!.GetValue<bool>());
    }

    // ======================= 中途データ（コードの必須3、臨床安全の必須2。HZ-111） =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task AC2_accepted_medical_data_that_is_at_the_receipt_system_keeps_the_visit_a_match()
    {
        var r = await Ready431Async();
        _ = await SendMdIdAsync(r);

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("match", KindOf(item!));
        Assert.Empty(Reasons(item));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task AC2_accepted_medical_data_missing_at_the_receipt_system_is_a_mismatch()
    {
        var r = await Ready431Async();
        _ = await SendMdIdAsync(r);
        // レセコンの側で中途データが消えた（照会が空の一覧を返す）
        Next("FindMedicalDataAsync", (_, _, _) => Task.FromResult<ReceiptMedicalDataListOutcome>(new ReceiptMedicalDataListOutcome.Listed([])));

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        Assert.Equal(["medical_data_missing"], Reasons(item));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task AC2_another_medical_data_entered_at_the_receipt_system_besides_the_accepted_one_is_a_mismatch()
    {
        var r = await Ready431Async();
        _ = await SendMdIdAsync(r);
        Md().Place(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", "D0001", DateTimeOffset.UtcNow.AddMinutes(-5));

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        Assert.Equal(["medical_data_extra"], Reasons(item));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task AC2_deleted_medical_data_still_at_the_receipt_system_is_a_mismatch()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("deleted", await DeletionStatusAsync(r));
        Assert.Equal("match", KindOf(ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId)!)); // 対照：消えていれば一致
        // 削除を受理と読んだのに、レセコンには古い世代が残っている（12.9）
        Md().Place(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", "D0001", DateTimeOffset.UtcNow.AddMinutes(-5));

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        Assert.Equal(["medical_data_left"], Reasons(item));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task AC2_medical_data_only_said_to_be_fixed_at_the_receipt_system_is_never_counted_as_a_match()
    {
        // 会計済みで削除がレセコンに拒まれ、職員が「レセコンで直した」と記録した（12.5 の最後の項：一致とは数えない）
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Md().MarkBilled(r.S.Tenant.Id, (await MdLedgerAsync(md))[0].DataRef!);
        await CorrectRecordAsync(r, r.RecordVersionId);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("rejected", await DeletionStatusAsync(r));
        await FixedAtReceiptOkAsync(r, md);

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        // 削除が拒まれた古い世代がレセコンに残っている（臨床安全の必須1。PR #482）うえに、「直した」と言っているだけ
        Assert.Equal(["medical_data_deletion_not_done", "medical_data_fixed_at_receipt"], Reasons(item));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task HZ111_medical_data_whose_deletion_was_rejected_and_not_fixed_is_a_mismatch_not_a_match()
    {
        // 会計済みで削除がレセコンに拒まれ、職員はまだ直していない・「直した」とも記録していない（PR #482 の臨床安全の必須1）。
        // 訂正前の処方がレセコンに残っているので、元の世代の受理で「一致」にしない
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Md().MarkBilled(r.S.Tenant.Id, (await MdLedgerAsync(md))[0].DataRef!);
        await CorrectRecordAsync(r, r.RecordVersionId);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("rejected", await DeletionStatusAsync(r));

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        Assert.Equal(["medical_data_deletion_not_done"], Reasons(item));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task HZ111_medical_data_whose_deletion_was_found_still_present_is_a_mismatch_until_the_resend_deletes_it()
    {
        // 削除の応答が途切れ、照会で「まだ残っている」と分かった（12.4）。消したいのに残っているので食い違い
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);
        Respond("DeleteMedicalDataAsync", "Unknown", "Timeout", null);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var deletion = (await DeletionOfAsync(md))!;
        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(r.S.Clerk, deletion, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal("still_present", await DeletionStatusAsync(r));

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        Assert.Equal(["medical_data_deletion_not_done"], Reasons(item));

        // 対照：削除を送り直して消えれば一致
        Assert.Equal(HttpStatusCode.OK, (await ResendAsync(r.S.Clerk, deletion, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal("deleted", await DeletionStatusAsync(r));
        Assert.Equal("match", KindOf(ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId)!));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task HZ111_medical_data_whose_deletion_was_not_delivered_is_a_mismatch()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);
        Respond("DeleteMedicalDataAsync", "NotDelivered");
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("not_delivered", await DeletionStatusAsync(r));

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        Assert.Equal(["medical_data_deletion_not_done"], Reasons(item));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task AC5_when_the_medical_data_cannot_be_listed_the_run_could_not_reconcile_and_shows_no_match()
    {
        var r = await Ready431Async();
        _ = await SendMdIdAsync(r);
        Md().FailList(r.S.Tenant.Id, r.R.Number, r.R.Today, "01");
        var items = await ItemRowsAsync(r.S.Tenant);

        var run = await RunOkAsync(r.S.Clerk, r.R.Today);

        Assert.Equal("could_not_reconcile", (string?)run["outcome"]);
        Assert.Equal("medical_data_list_unavailable", (string?)run["unknownCause"]);
        Assert.Empty(ItemsOf(run));
        Assert.Equal(items, await ItemRowsAsync(r.S.Tenant));

        Md().FailList(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", restore: true);
        Assert.Equal("match", KindOf(ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId)!));
    }

    // ======================= 照合した職員・日時（コードの必須4、セキュリティの推奨1。REQ-504 の3） =======================

    [Fact]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_the_run_keeps_the_staff_who_reconciled_not_the_sender_and_a_db_time_apart_from_the_service_date()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1); // 送ったのは s.Clerk
        var staff = await CreateStaffAsync(s.Tenant, "test-user-17", "架空 医事二", Role.Clerk);
        var other = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await other.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        var otherStaff = staff.StaffId;
        var yesterday = r.R.Today.AddDays(-1);
        var before = (DateTime)(await ScalarAdminAsync("SELECT now()"))!;

        var run = await RunOkAsync(other, yesterday);

        var after = (DateTime)(await ScalarAdminAsync("SELECT now()"))!;
        var row = await ScalarAdminAsync("SELECT reconciled_by::text || '|' || service_date::text FROM billing_link.reconciliation_run WHERE id = @i", ("i", Guid.Parse((string)run["runId"]!)));
        Assert.Equal($"{otherStaff}|{D(yesterday)}", row);
        var at = (DateTime)(await ScalarAdminAsync("SELECT reconciled_at FROM billing_link.reconciliation_run WHERE id = @i", ("i", Guid.Parse((string)run["runId"]!))))!;
        Assert.InRange(at, before, after);
        Assert.NotEqual(s.ClerkStaffId, otherStaff);
        Assert.Equal(otherStaff.ToString(), (string?)run["reconciledBy"]);
        Assert.Equal(D(yesterday), (string?)run["serviceDate"]);
        var kinds = (string?)await ScalarAdminAsync("SELECT string_agg(kind, ' ') FROM billing_link.reconciliation_item WHERE tenant_id = @t", ("t", s.Tenant.Id));
        Assert.Null(kinds); // 前日には何もない（行の種類の語は値として比べる。"mismatch" に含まれる "match" で通らない）
        var today = await RunOkAsync(other, r.R.Today);
        Assert.Equal(["match"], ((string?)await ScalarAdminAsync(
            "SELECT string_agg(kind, ' ') FROM billing_link.reconciliation_item WHERE run_id = @i", ("i", Guid.Parse((string)today["runId"]!))))!.Split(' '));
    }

    // ======================= 未ログイン・形の誤った ID（コードの推奨1、セキュリティの推奨5） =======================

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_reading_a_result_without_a_login_is_401()
    {
        var s = await SetUpReceptionAsync();
        var run = await RunOkAsync(s.Clerk, await DbTodayAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync($"{Recon}/{(string)run["runId"]!}")).StatusCode);
    }

    [Theory]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("..%2Fx")]
    [InlineData("1%20OR%201%3D1")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789")]
    public async Task AC2_a_run_id_that_is_not_an_id_is_404_not_500(string runId)
    {
        var s = await SetUpReceptionAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await s.Clerk.GetAsync($"{Recon}/{runId}")).StatusCode);
    }

    // ======================= 記録・指示を開く（コードの推奨4。REQ-504 の2） =======================

    [Fact]
    [Trait("Req", "REQ-504-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC4_a_mismatch_row_opens_the_prescriptions_sent_and_the_records_of_the_encounter()
    {
        var r = await Ready431Async();
        // ZERO が送った受付時刻から1分ずらす。固定の時刻だと、受付がその分に作られた回に visit_time の相違が出ない（#1096）
        var sent = TimeOnly.Parse((string)(await ScalarAdminAsync(
            "SELECT visit_time::text FROM billing_link.submission WHERE encounter_id = @e AND kind = 'visit_registration' AND generation = 1",
            ("e", Guid.Parse(r.EncounterId))))!, System.Globalization.CultureInfo.InvariantCulture);
        Means().FixReceiptSide(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", sent.AddMinutes(1), "D0002");

        var item = ItemOfEncounter(await RunOkAsync(r.S.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        Assert.Equal(["physician", "visit_time"], Reasons(item));
        var encounter = (string)item!["encounterId"]!;
        Assert.Equal(HttpStatusCode.OK, (await r.S.Clerk.GetAsync($"/api/encounters/{encounter}/medical-data-preview")).StatusCode); // 指示（処方）
        var records = await r.S.Physician.GetAsync($"/api/encounters/{encounter}/records"); // 記録（記録を見られる職種で）
        Assert.Equal(HttpStatusCode.OK, records.StatusCode);
        Assert.Contains(r.RecordId, await records.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    // ======================= 届いたが応答が途切れた送信・encounter_already_linked の相手（臨床安全の推奨2・3、コードの推奨2・3） =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_an_unknown_that_reached_the_receipt_system_shows_its_ledger_state_and_the_receipt_only_row_points_back_to_the_encounter()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);
        ForwardThenRespond("SubmitVisitAsync", "Unknown", "Timeout", null); // 相手には受付ができ、応答だけが途切れた
        Assert.Equal("unknown", Status(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK)));

        var run = await RunOkAsync(s.Clerk, r.R.Today);

        var zero = ItemOfEncounter(run, r.EncounterId);
        Assert.Equal("zero_only", KindOf(zero!));
        Assert.Equal("unknown", (string?)zero!["zeroVisitState"]); // 照会が要る（レセコンで受付を取り消す前に照会する）
        var only = Assert.Single(ItemsOf(run), i => KindOf(i!) == "receipt_only");
        Assert.Equal(r.EncounterId, (string?)only!["relatedEncounterId"]);
        Assert.Equal(r.R.Number, (string?)only["receipt"]!["patientNumber"]);
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC3_the_receipt_only_row_made_by_an_encounter_already_linked_send_names_that_encounter_and_another_patients_row_does_not()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);
        var unrelated = ReceiptSide(s.Tenant.Id, NewNumber(), today, "ﾃｽﾄ", new DateOnly(1980, 1, 1), time: new TimeOnly(11, 0, 0)); // 別の患者の、ORCA で受け付けた受付
        var otherRef = $"QA{Guid.NewGuid().ToString("N")[..10]}";
        Next("SubmitVisitAsync", (m, a, inner) =>
        {
            InsertVisitLinkAsOwnerAsync(s, r.EncounterId, r.PatientId, r.R.Number, today, otherRef).GetAwaiter().GetResult();
            try
            {
                return m.Invoke(inner, a)!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        });
        var state = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        Assert.Equal("encounter_already_linked", (await LedgerAsync(SubmissionIdOf(state)))[^1].Cause);

        var run = await RunOkAsync(s.Clerk, today);

        var orphans = ItemsOf(run).Where(i => KindOf(i!) == "receipt_only").ToList();
        Assert.Equal(2, orphans.Count);
        var made = Assert.Single(orphans, i => (string?)i!["relatedEncounterId"] == r.EncounterId);
        Assert.Equal(r.R.Number, (string?)made!["receipt"]!["patientNumber"]);
        Assert.NotEqual(unrelated, (string?)made["externalVisitRef"]);
        Assert.Null((string?)ItemOfVisit(run, unrelated)!["relatedEncounterId"]); // 別の患者の受付は、取り消す相手として示さない
    }

    // ======================= 別の医療機関で受付の識別子が同じ（セキュリティの推奨2） =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_the_same_visit_ref_in_another_clinic_is_matched_only_within_each_clinic()
    {
        var a = await SetUpReceptionAsync();
        var r = await SentAsync(a, 1);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherOnly = ReceiptSide(other.Tenant.Id, NewNumber(), r.R.Today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));
        Assert.Equal(await VisitRefOfAsync(r), otherOnly); // 模擬の相手は医療機関ごと・日ごとの連番なので、同じ値になる（この試験の前提）

        Assert.Equal("receipt_only", KindOf(ItemOfVisit(await RunOkAsync(other.Clerk, r.R.Today), otherOnly)!));
        Assert.Equal("match", KindOf(ItemOfEncounter(await RunOkAsync(a.Clerk, r.R.Today), r.EncounterId)!));
    }

    // ======================= ログ（セキュリティの推奨3） =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_the_logs_carry_no_patient_name_of_either_side()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        Means().FixReceiptSide(s.Tenant.Id, r.R.Number, r.R.Today, "01", new TimeOnly(9, 30, 0), "D0002");
        var name = (string?)await ScalarAdminAsync(
            "SELECT name FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(r.PatientId)));
        var kana = (string?)await ScalarAdminAsync(
            "SELECT name_kana FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(r.PatientId)));

        await RunOkAsync(s.Clerk, r.R.Today);

        Assert.False(string.IsNullOrEmpty(name));
        AssertNoWordInLogs(name!, kana!);
    }
}
