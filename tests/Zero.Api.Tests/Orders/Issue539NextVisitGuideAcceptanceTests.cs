using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 次回の目安の記録・変更・取り除き・読みと、受付の取消との関係（#539 の作る順 NV-a、リスクA）の受入試験。実装より先に qa が書いた。
/// 設計メモ docs/specs/next-visit-guide.md の 12.1 の NV-1〜NV-5・NV-14（5.2・5.3・6.1〜6.4・7.1・8節）。要求：REQ-512 の1、REQ-701。
/// </summary>
public sealed class Issue539NextVisitGuideAcceptanceTests : Issue539NextVisitTestBase
{
    // ---------- NV-1 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    public async Task NV1_REQ512_1_physician_records_a_date_a_weeks_and_a_months_guide_with_memo_and_each_is_kept_as_version_1()
    {
        var (s, today) = await NvAsync();
        var p1 = await PatientAsync(s, 0);
        var p2 = await PatientAsync(s, 1);
        var p3 = await PatientAsync(s, 2);
        var e1 = await EncounterAtAsync(s, p1, 0);
        var e2 = await EncounterAtAsync(s, p2, 0);
        var e3 = await EncounterAtAsync(s, p3, 0);

        foreach (var (e, p, body) in new[]
                 {
                     (e1, p1, GuideBody(p1, null, "date", targetDate: today.AddDays(30), memo: "架空のメモ：次回 栄養指導")),
                     (e2, p2, GuideBody(p2, null, "weeks", intervalCount: 4)),
                     (e3, p3, GuideBody(p3, null, "months", intervalCount: 3, memo: "架空のメモ：次回 採血")),
                 })
        {
            var response = await PutGuideAsync(s.Physician, e, body);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"記録が {(int)response.StatusCode}");
            Assert.True((bool)(await JsonOf(response))!["changed"]!);
        }

        // 版1・kind set・サーバーが計算した目安の日・メモ・記録した医師（DB の保存の形で確かめる）
        async Task<string> Row(string encounterId) => (string)(await ScalarAdminAsync("""
            SELECT v.version_number || '|' || v.kind || '|' || v.basis || '|' || coalesce(v.interval_count::text, '-') || '|' || to_char(v.target_date, 'YYYY-MM-DD') || '|' ||
                   coalesce(v.memo, '-') || '|' || v.recorded_by || '|' || g.patient_id || '|' || to_char(g.service_date, 'YYYY-MM-DD') || '|' || to_char(v.base_date, 'YYYY-MM-DD')
            FROM orders.next_visit_guide_version v JOIN orders.next_visit_guide g ON g.tenant_id = v.tenant_id AND g.id = v.guide_id
            WHERE g.encounter_id = @e
            """, ("e", Guid.Parse(encounterId))))!;
        var doctor = s.PhysicianStaff.StaffId;
        Assert.Equal($"1|set|date|-|{D(today.AddDays(30))}|架空のメモ：次回 栄養指導|{doctor}|{p1}|{D(today)}|{D(today)}", await Row(e1));
        Assert.Equal($"1|set|weeks|4|{D(today.AddDays(28))}|-|{doctor}|{p2}|{D(today)}|{D(today)}", await Row(e2));
        Assert.Equal($"1|set|months|3|{D(today.AddMonths(3))}|架空のメモ：次回 採血|{doctor}|{p3}|{D(today)}|{D(today)}", await Row(e3));

        // 読みでも同じ中身が返り、記録した医師と時刻が出る
        var read = await ReadGuideOkAsync(s.Clerk, e1, p1);
        Assert.Equal(e1, (string)read["encounterId"]!);
        Assert.Equal(D(today), (string)read["baseDate"]!);
        Assert.Equal(1, (int)read["guide"]!["versionNumber"]!);
        Assert.Equal("set", (string)read["guide"]!["kind"]!);
        Assert.Equal(D(today.AddDays(30)), (string)read["guide"]!["targetDate"]!);
        Assert.Equal("架空のメモ：次回 栄養指導", (string)read["guide"]!["memo"]!);
        Assert.Equal(doctor.ToString(), (string)read["guide"]!["recordedBy"]!["staffId"]!);
        Assert.False(string.IsNullOrEmpty((string?)read["guide"]!["recordedAt"]));
        Assert.Single(read["versions"]!.AsArray());

        // 監査：記録ごとに1件（患者ID つき）、読み1回に1件
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "next_visit_guide.recorded", p1));
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "next_visit_guide.recorded", p2));
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "next_visit_guide.viewed", p1));
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Dietitian)]
    public async Task NV1_REQ701_nurse_clerk_and_dietitian_cannot_record_or_remove_a_guide_403_with_a_denial_and_nothing_written(Role role)
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, 0);
        var other = await PatientAsync(s, 1);
        var eOther = await EncounterAtAsync(s, other, 0);
        await SetDateGuideOkAsync(s.Physician, eOther, other, today.AddDays(28)); // 取り除きの対象
        var (browser, _) = await RoleAsync(s, role, 40);
        var before = await GuideRowsOfTenantAsync(s.Tenant);
        var deniedBefore = await DenialsAsync(s.Tenant);

        var record = await PutGuideAsync(browser, e, GuideBody(p, null, "weeks", intervalCount: 4));
        var remove = await RemoveGuideAsync(browser, eOther, other, 1, "withdrawn");

        Assert.Equal(HttpStatusCode.Forbidden, record.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
        Assert.Equal(before, await GuideRowsOfTenantAsync(s.Tenant));
        Assert.Equal("set", await CurrentKindAsync(eOther));
        Assert.True(await DenialsAsync(s.Tenant) >= deniedBefore + 2, "403 の拒否の記録が残っていない");
    }

    // ---------- NV-2 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    public async Task NV2_a_change_adds_version_2_and_keeps_version_1_and_saving_the_same_content_adds_no_version()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, 0);
        await SetGuideOkAsync(s.Physician, e, p, "weeks", intervalCount: 4, memo: "架空のメモ：一");
        var v1 = (string)(await ScalarAdminAsync("SELECT v.id::text || v.target_date::text || v.memo FROM orders.next_visit_guide_version v WHERE v.patient_id = @p AND v.version_number = 1", ("p", Guid.Parse(p))))!;

        var change = await PutGuideAsync(s.Physician, e, GuideBody(p, 1, "months", intervalCount: 2, memo: "架空のメモ：二"));
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.True((bool)(await JsonOf(change))!["changed"]!);
        Assert.Equal(2, await CurrentVersionAsync(e));
        Assert.Equal(v1, (string)(await ScalarAdminAsync("SELECT v.id::text || v.target_date::text || v.memo FROM orders.next_visit_guide_version v WHERE v.patient_id = @p AND v.version_number = 1", ("p", Guid.Parse(p))))!);

        var read = await ReadGuideOkAsync(s.Physician, e, p);
        Assert.Equal(D(today.AddMonths(2)), (string)read["guide"]!["targetDate"]!);
        Assert.Equal([1, 2], read["versions"]!.AsArray().Select(v => (int)v!["versionNumber"]!).ToArray());
        Assert.Equal(D(today.AddDays(28)), (string)read["versions"]![0]!["targetDate"]!);

        // 同じ中身の保存：200・changed = false・版は増えない・監査も足さない
        var recordedBefore = await AuditCountAsync(s.Tenant, "next_visit_guide.recorded", p);
        var same = await PutGuideAsync(s.Physician, e, GuideBody(p, 2, "months", intervalCount: 2, memo: "架空のメモ：二"));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.False((bool)(await JsonOf(same))!["changed"]!);
        Assert.Equal(2, await CurrentVersionAsync(e));
        Assert.Equal((1L, 2L), await GuideRowsOfPatientAsync(p));
        Assert.Equal(recordedBefore, await AuditCountAsync(s.Tenant, "next_visit_guide.recorded", p));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    public async Task NV2_resending_the_same_requestId_returns_200_without_a_new_version_but_other_content_or_another_encounter_is_409_request_id_reused()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, 0);
        var q = await PatientAsync(s, 1);
        var eq = await EncounterAtAsync(s, q, 0);
        var requestId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.OK, (await PutGuideAsync(s.Physician, e, GuideBody(p, null, "weeks", intervalCount: 4, requestId: requestId))).StatusCode);
        var resend = await PutGuideAsync(s.Physician, e, GuideBody(p, null, "weeks", intervalCount: 4, requestId: requestId));
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal((1L, 1L), await GuideRowsOfPatientAsync(p));

        var differentContent = await PutGuideAsync(s.Physician, e, GuideBody(p, null, "weeks", intervalCount: 8, requestId: requestId));
        await AssertProblemAsync(differentContent, HttpStatusCode.Conflict, "request-id-reused");
        Assert.DoesNotContain("\"intervalCount\"", await differentContent.Content.ReadAsStringAsync(Ct)); // 前の中身を返さない

        var otherEncounter = await PutGuideAsync(s.Physician, eq, GuideBody(q, null, "weeks", intervalCount: 4, requestId: requestId));
        await AssertProblemAsync(otherEncounter, HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal((1L, 1L), await GuideRowsOfPatientAsync(p));
        Assert.Equal((0L, 0L), await GuideRowsOfPatientAsync(q));

        // 取り除きの送り直しも同じ（比べる中身は cause・reason）
        var removeId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await RemoveGuideAsync(s.Physician, e, p, 1, "withdrawn", "架空の理由：次回なし", removeId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RemoveGuideAsync(s.Physician, e, p, 1, "withdrawn", "架空の理由：次回なし", removeId)).StatusCode);
        Assert.Equal((1L, 2L), await GuideRowsOfPatientAsync(p));
        await AssertProblemAsync(await RemoveGuideAsync(s.Physician, e, p, 1, "mixup", "架空の理由：次回なし", removeId), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal("removed:withdrawn", await CurrentKindAsync(e));
        _ = today;
    }

    // ---------- NV-3 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    public async Task NV3_period_target_dates_are_computed_like_DateOnly_AddMonths_month_end_and_leap_year_and_4_weeks_is_28_days()
    {
        var (s, today) = await NvAsync();
        var cases = new (DateOnly Base, string Basis, int Count, DateOnly Expected)[]
        {
            (new DateOnly(2025, 1, 31), "months", 1, new DateOnly(2025, 2, 28)),
            (new DateOnly(2024, 1, 31), "months", 1, new DateOnly(2024, 2, 29)),
            (new DateOnly(2025, 3, 31), "months", 24, new DateOnly(2027, 3, 31)),
            (new DateOnly(2025, 1, 31), "weeks", 4, new DateOnly(2025, 2, 28)),
            (new DateOnly(2025, 6, 1), "weeks", 104, new DateOnly(2025, 6, 1).AddDays(728)),
        };
        for (var i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            Assert.Equal(c.Expected, c.Basis == "months" ? c.Base.AddMonths(c.Count) : c.Base.AddDays(7 * c.Count)); // 期待値の自己確認
            var p = await PatientAsync(s, i);
            var e = await EncounterAtAsync(s, p, c.Base.DayNumber - today.DayNumber);
            Assert.Equal(c.Base, await ServiceDateInDbAsync(e));
            await SetGuideOkAsync(s.Physician, e, p, c.Basis, intervalCount: c.Count);
            var read = await ReadGuideOkAsync(s.Physician, e, p);
            Assert.True(D(c.Expected) == (string)read["guide"]!["targetDate"]!, $"{D(c.Base)} + {c.Count} {c.Basis} の目安の日");
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    public async Task NV3_bodies_whose_target_is_not_after_the_visit_out_of_range_or_mismatched_are_400_and_nothing_is_written()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, 0);

        await AssertProblemAsync(await PutGuideAsync(s.Physician, e, GuideBody(p, null, "date", targetDate: today)), HttpStatusCode.BadRequest, "next-visit-guide-not-after-visit");
        await AssertProblemAsync(await PutGuideAsync(s.Physician, e, GuideBody(p, null, "date", targetDate: today.AddDays(-1))), HttpStatusCode.BadRequest, "next-visit-guide-not-after-visit");
        foreach (var body in new[]
                 {
                     GuideBody(p, null, "date", targetDate: today.AddDays(732)),                      // 731日を超える
                     GuideBody(p, null, "date"),                                                       // 日付がない
                     GuideBody(p, null, "date", targetDate: today.AddDays(10), intervalCount: 2),     // 日付に数がある
                     GuideBody(p, null, "weeks"),                                                      // 数がない
                     GuideBody(p, null, "weeks", targetDate: today.AddDays(28), intervalCount: 4),    // 期間に日付がある
                     GuideBody(p, null, "weeks", intervalCount: 0),
                     GuideBody(p, null, "weeks", intervalCount: 105),
                     GuideBody(p, null, "months", intervalCount: 25),
                     GuideBody(p, null, "days", intervalCount: 10),                                    // 知らない basis
                     GuideBody(p, null, "weeks", intervalCount: 4, memo: new string('あ', 501)),
                     GuideBody(p, null, "weeks", intervalCount: 4, memo: "架空\u0007のメモ"),          // 制御文字（改行・タブ以外）
                     GuideBody(p, null, "weeks", intervalCount: 4, memo: ""),                          // 空のメモ（DB は 1〜500 字）
                 })
        {
            var response = await PutGuideAsync(s.Physician, e, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{body.ToJsonString()} が {(int)response.StatusCode}");
        }

        Assert.Equal((0L, 0L), await GuideRowsOfPatientAsync(p));
        // 改行・タブは通る
        Assert.Equal(HttpStatusCode.OK, (await PutGuideAsync(s.Physician, e, GuideBody(p, null, "weeks", intervalCount: 4, memo: "架空の一行目\n\t二行目"))).StatusCode);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    public async Task NV3_db_checks_and_foreign_keys_reject_rows_inserted_without_the_application()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var other = await PatientAsync(s, 1);
        var e = await EncounterAtAsync(s, p, 0);
        var guide = Guid.NewGuid();
        var baseDate = new DateOnly(2025, 1, 31);
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("INSERT INTO orders.next_visit_guide (id, tenant_id, encounter_id, patient_id, service_date, created_by) VALUES (@g, @t, @e, @p, @d, @by)",
            ("g", guide), ("t", s.Tenant.Id), ("e", Guid.Parse(e)), ("p", Guid.Parse(p)), ("d", baseDate), ("by", s.PhysicianStaff.StaffId));

        const string insert = """
            INSERT INTO orders.next_visit_guide_version (id, tenant_id, guide_id, patient_id, base_date, version_number, previous_version_number, previous_kind,
              kind, basis, interval_count, target_date, memo, removal_cause, removal_reason, request_id, recorded_by)
            VALUES (gen_random_uuid(), @t, @g, @p, @b, @n, @pn, @pk, @k, @basis, @c, @td, NULL, @rc, NULL, gen_random_uuid(), @by)
            """;
        Task Version(int n, int? pn, string? pk, string kind, string? basis, int? count, DateOnly? target, string? cause = null, Guid? patient = null, DateOnly? b = null) =>
            Exec(insert, ("t", s.Tenant.Id), ("g", guide), ("p", patient ?? Guid.Parse(p)), ("b", b ?? baseDate), ("n", n), ("pn", pn), ("pk", pk), ("k", kind),
                ("basis", basis), ("c", count), ("td", target), ("rc", cause), ("by", s.PhysicianStaff.StaffId));
        async Task Rejected(string sqlState, Func<Task> act, string what)
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(act);
            Assert.True(sqlState == ex.SqlState, $"{what}：{ex.SqlState} {ex.ConstraintName}");
        }

        await Rejected("23514", () => Version(1, null, null, "removed", null, null, null, "withdrawn"), "1件目が取り除き");
        await Rejected("23514", () => Version(1, null, null, "set", "weeks", 4, baseDate.AddDays(27)), "4週の目安の日が計算と違う");
        await Rejected("23514", () => Version(1, null, null, "set", "months", 1, new DateOnly(2025, 3, 3)), "1か月の目安の日が月末に丸めていない");
        await Rejected("23514", () => Version(1, null, null, "set", "date", null, baseDate), "目安の日が基準の日と同じ");
        await Rejected("23514", () => Version(1, null, null, "set", "date", null, baseDate.AddDays(732)), "731日を超える");
        await Rejected("23514", () => Version(1, null, null, "set", "date", 3, baseDate.AddDays(10)), "date に数がある");
        await Rejected("23503", () => Version(1, null, null, "set", "date", null, baseDate.AddDays(10), patient: Guid.Parse(other)), "別の患者の版");
        await Rejected("23503", () => Version(1, null, null, "set", "date", null, new DateOnly(2025, 3, 1), b: new DateOnly(2025, 2, 1)), "別の基準の日の版");

        await Version(1, null, null, "set", "months", 1, new DateOnly(2025, 2, 28)); // 月末に丸めた日は通る
        await Rejected("23505", () => Version(1, null, null, "set", "date", null, baseDate.AddDays(10)), "同じ番号の版");
        await Rejected("23514", () => Version(2, null, null, "removed", null, null, null, "mixup"), "2件目でつながりがない");
        await Rejected("23514", () => Version(2, 1, "set", "removed", null, null, null, null), "理由の種類のない取り除き");
        await Rejected("23503", () => Version(2, 1, "removed", "set", "date", null, baseDate.AddDays(10)), "前の版の種類を偽る");
        await Version(2, 1, "set", "removed", null, null, null, "withdrawn");
        await Rejected("23514", () => Version(3, 2, "removed", "removed", null, null, null, "mixup"), "取り除きの後の取り除き");
        await Version(3, 2, "removed", "set", "date", null, baseDate.AddDays(10)); // 取り除きの後の記録は通る

        // 実行用の接続（zero_app）は UPDATE・DELETE できない（追記だけ）
        await using var app = new NpgsqlConnection(Root.Database.ConnectionString);
        await app.OpenAsync(Ct);
        foreach (var sql in new[] { "UPDATE orders.next_visit_guide_version SET memo = 'x'", "DELETE FROM orders.next_visit_guide_version", "UPDATE orders.next_visit_guide SET service_date = service_date", "DELETE FROM orders.next_visit_guide" })
        {
            await using var command = new NpgsqlCommand(sql, app);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.True(ex.SqlState == "42501", $"{sql}：{ex.SqlState}");
        }

        _ = today;
    }

    // ---------- NV-4 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    [Trait("Hazard", "HZ-001")]
    public async Task NV4_patient_check_recording_removing_or_reading_with_another_patients_id_is_409_context_mismatch_writes_nothing_and_leaves_a_denial()
    {
        var (s, today) = await NvAsync();
        // 同じ読みの2人（P1・P1'）。P1 の受付に、P1' の患者ID を本文に入れて送る（[S-154] の型）
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p1b = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var e1 = await EncounterAtAsync(s, p1, 0);
        var e1b = await EncounterAtAsync(s, p1b, 0);
        await SetDateGuideOkAsync(s.Physician, e1b, p1b, today.AddDays(28), "架空のメモ：P1' の目安");
        var before1 = await GuideRowsOfPatientAsync(p1);
        var before1b = await GuideRowsOfPatientAsync(p1b);
        var denied = await DenialsAsync(s.Tenant);

        await AssertProblemAsync(await PutGuideAsync(s.Physician, e1, GuideBody(p1b, null, "weeks", intervalCount: 4)), HttpStatusCode.Conflict, "next-visit-guide-context-mismatch");
        await AssertProblemAsync(await PutGuideAsync(s.Physician, e1b, GuideBody(p1, 1, "weeks", intervalCount: 8)), HttpStatusCode.Conflict, "next-visit-guide-context-mismatch");
        await AssertProblemAsync(await RemoveGuideAsync(s.Physician, e1b, p1, 1, "mixup"), HttpStatusCode.Conflict, "next-visit-guide-context-mismatch");
        var read = await ReadGuideAsync(s.Clerk, e1b, p1);
        await AssertProblemAsync(read, HttpStatusCode.Conflict, "next-visit-guide-context-mismatch");
        var raw = await read.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("架空のメモ", raw);
        Assert.DoesNotContain(D(today.AddDays(28)), raw);
        Assert.DoesNotContain("priorGuide", raw);

        Assert.Equal(before1, await GuideRowsOfPatientAsync(p1));
        Assert.Equal(before1b, await GuideRowsOfPatientAsync(p1b));
        Assert.Equal("set", await CurrentKindAsync(e1b));
        Assert.True(await DenialsAsync(s.Tenant) >= denied + 4, "照合の誤りの拒否の記録が残っていない");
        Assert.Equal(0, await AuditCountAsync(s.Tenant, "next_visit_guide.viewed", p1));
    }

    // ---------- NV-5 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    public async Task NV5_two_saves_with_the_same_expected_version_at_once_let_only_one_through_and_the_other_is_409_changed()
    {
        var (s, today) = await NvAsync();
        var (other, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        for (var round = 0; round < 3; round++)
        {
            var p = await PatientAsync(s, round);
            var e = await EncounterAtAsync(s, p, 0);
            int? expected = round == 0 ? null : await SetGuideOkAsync(s.Physician, e, p, "weeks", intervalCount: 2);
            var responses = await Task.WhenAll(
                PutGuideAsync(s.Physician, e, GuideBody(p, expected, "weeks", intervalCount: 4)),
                PutGuideAsync(other, e, GuideBody(p, expected, "weeks", intervalCount: 6)));
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            var loser = Assert.Single(responses, r => r.StatusCode != HttpStatusCode.OK);
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "next-visit-guide-changed");
            Assert.Equal((expected ?? 0) + 1, await CurrentVersionAsync(e));
            Assert.Equal((1L, (long)(expected ?? 0) + 1), await GuideRowsOfPatientAsync(p));
        }

        // 古い番号の保存も 409（今の版の番号を返す）
        var pp = await PatientAsync(s, 5);
        var ee = await EncounterAtAsync(s, pp, 0);
        await SetGuideOkAsync(s.Physician, ee, pp, "weeks", intervalCount: 2);
        await SetGuideOkAsync(s.Physician, ee, pp, "weeks", intervalCount: 3);
        var stale = await PutGuideAsync(other, ee, GuideBody(pp, 1, "weeks", intervalCount: 9));
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "next-visit-guide-changed");
        Assert.Equal(2, await CurrentVersionAsync(ee));
        _ = today;
    }

    // ---------- NV-14 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV14_a_set_guide_blocks_cancelling_the_encounter_but_after_mixup_or_withdrawn_it_can_be_cancelled_and_then_no_guide_can_be_recorded_or_removed()
    {
        var (s, today) = await NvAsync();
        var pSet = await PatientAsync(s, 0);
        var pMixup = await PatientAsync(s, 1);
        var pWithdrawn = await PatientAsync(s, 2);
        var eSet = await EncounterAtAsync(s, pSet, 0);
        var eMixup = await EncounterAtAsync(s, pMixup, 0);
        var eWithdrawn = await EncounterAtAsync(s, pWithdrawn, 0);
        foreach (var (e, p) in new[] { (eSet, pSet), (eMixup, pMixup), (eWithdrawn, pWithdrawn) })
            await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(28));

        await AssertProblemAsync(await CancelAsync(s.Clerk, eSet, pSet, "架空の理由：取り違え"), HttpStatusCode.Conflict, "encounter-has-records");
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, eSet));

        await RemoveGuideOkAsync(s.Physician, eMixup, pMixup, "mixup", "架空の理由：別の患者の目安");
        await RemoveGuideOkAsync(s.Physician, eWithdrawn, pWithdrawn, "withdrawn");
        await CancelEncounterOkAsync(s, eMixup, pMixup);
        await CancelEncounterOkAsync(s, eWithdrawn, pWithdrawn); // #866：withdrawn の受付も取り消せる

        foreach (var (e, p, cause) in new[] { (eMixup, pMixup, "mixup"), (eWithdrawn, pWithdrawn, "withdrawn") })
        {
            var versions = await GuideRowsOfPatientAsync(p);
            await AssertProblemAsync(await PutGuideAsync(s.Physician, e, GuideBody(p, 2, "weeks", intervalCount: 4)), HttpStatusCode.Conflict, "encounter-cancelled");
            await AssertProblemAsync(await RemoveGuideAsync(s.Physician, e, p, 2, cause == "mixup" ? "withdrawn" : "mixup"), HttpStatusCode.Conflict, "next-visit-guide-not-set");
            Assert.Equal(versions, await GuideRowsOfPatientAsync(p));

            // 取り消した後も、目安の読みは取り除きの版をそのまま返す
            var read = await ReadGuideOkAsync(s.Clerk, e, p);
            Assert.Equal("removed", (string)read["guide"]!["kind"]!);
            Assert.Equal(cause, (string)read["guide"]!["removalCause"]!);
            Assert.Equal([1, 2], read["versions"]!.AsArray().Select(v => (int)v!["versionNumber"]!).ToArray());

            // 取消した受付の行は目安の要約を出さない（6.5）
            var row = await EncounterRowAsync(s.Clerk, e);
            Assert.Null(row["nextVisitGuide"]);
            Assert.Equal(0, (int)row["nextVisitLabCount"]!);
            Assert.Null(row["nextAppointment"]);
        }

        // 「記録」の目安を取り除いていない受付は、取り除いた後なら取り消せる
        await RemoveGuideOkAsync(s.Physician, eSet, pSet, "mixup");
        await CancelEncounterOkAsync(s, eSet, pSet);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-1")]
    public async Task NV14_removing_a_guide_that_is_not_set_is_409_not_set_and_a_removed_guide_can_be_recorded_again_as_a_new_version()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, 0);
        await AssertProblemAsync(await RemoveGuideAsync(s.Physician, e, p, null, "withdrawn"), HttpStatusCode.Conflict, "next-visit-guide-not-set");
        await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(28));
        await RemoveGuideOkAsync(s.Physician, e, p, "withdrawn");
        await AssertProblemAsync(await RemoveGuideAsync(s.Physician, e, p, 2, "mixup"), HttpStatusCode.Conflict, "next-visit-guide-not-set");
        Assert.Equal(3, await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(35)));
        Assert.Equal(1, await AuditCountAsync(s.Tenant, "next_visit_guide.removed", p));
        Assert.Equal(2, await AuditCountAsync(s.Tenant, "next_visit_guide.recorded", p));
    }
}
