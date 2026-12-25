using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の取り込みと照合（#533、リスクA）の実装の PR で足した試験。受入テスト（PR #654）とは別に、実装者が書いた。
/// 1. 臨床安全の確認（PR #654）の推奨：性別の組（女性・不明・その他の患者）、「次回の受診時」の印と結果（HZ-501 の場面を含む）、取り消した指示への結び付けをトリガーが拒むこと、
///    患者番号だけが違う組の並べの印。
/// 2. 受入テストのうち、試験の前提が実装と食い違って途中で止まるもの（PR 本文と最終報告に書いた）の、確かめたいことそのもの。受入テストは変えていない。
/// 3. PR #655 のレビューの必須の直し：拒んだ取り込みの理由が拒否の行に残り、監査がその行を指すこと（コードレビュー必須2）、
///    採取日が選んだ指示の診療日より前の報告を手で結び付けるときは違いになり理由が要ること（臨床安全レビュー必須1）。
/// </summary>
public sealed class Issue533ImplementationTests : Issue533LabResultTestBase
{
    private const string TriggerGuard = "ZR005";
    private const string ForeignKey = "23503";

    private string App => Root.Database.ConnectionString;

    private static JsonObject PersonWithSex(int i, string sex)
    {
        var body = Person(i);
        body["sex"] = sex;
        return body;
    }

    // ---------- 推奨1：性別の組（6.2 の性別の対応。M ↔ male、F ↔ female だけが同じ） ----------

    [Theory]
    [Trait("Req", "REQ-601-3")]
    [Trait("Hazard", "HZ-001")]
    [InlineData("female", "F", true)]
    [InlineData("female", "M", false)]
    [InlineData("female", "U", false)]
    [InlineData("unknown", "U", false)] // 不明どうしでも同じとみなさない（別人を通さない）
    [InlineData("unknown", "M", false)]
    [InlineData("unknown", "F", false)]
    [InlineData("other", "U", false)]
    [InlineData("other", "M", false)]
    [InlineData("other", "F", false)]
    [InlineData("male", "F", false)]
    public async Task LR2_sex_pairs_for_female_unknown_and_other_patients_only_F_female_passes_and_every_other_pair_is_demographics_mismatch(string patientSex, string fileSex, bool links)
    {
        var c = await LrSetupAsync();
        var p3 = await RegisterOkAsync(c.S.Clerk, PersonWithSex(3, patientSex));
        var e3 = await CreateOkAsync(c.S.Clerk, CreateBody(p3.Id, c.S));
        var (o3, _) = await FinalizedLabAsync(c.S, c.M, p3.Id, e3);

        var body = await ImportOkAsync(c.S.Clerk, File([R("SX", o3, p3.Number, c.Today, person: 3, sex: fileSex)]));

        Assert.Equal(links ? 1 : 0, (int)body["linkedCount"]!);
        Assert.Equal(links ? null : "demographics-mismatch", await ReasonOfAsync(c, "SX"));
        Assert.Equal(links ? 1 : 0, await LiveLinksAsync(c.S.Tenant));
    }

    // ---------- 推奨2：「次回の受診時」の印と結果（LR-10・HZ-501） ----------

    private async Task<string> EncounterOnAsync(Setup s, string patientId, int offsetDays)
    {
        var id = await CreateOkAsync(s.Clerk, CreateBody(patientId, s));
        if (offsetDays != 0) await ShiftServiceDateAsync(id, offsetDays);
        return id;
    }

    [Fact]
    [Trait("Req", "REQ-601-7")]
    [Trait("Req", "REQ-410-5")]
    [Trait("Hazard", "HZ-501")]
    public async Task LR10_a_next_visit_order_is_counted_on_the_next_visit_before_its_result_and_not_after_and_comes_back_when_the_link_is_undone()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        await SeedSourceAsync(s.Tenant, SourceCode);
        var today = await TodayAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var d28 = await EncounterOnAsync(s, p1.Id, -28);
        var (order, _) = await FinalizedLabAsync(s, m, p1.Id, d28);
        var d0 = await EncounterOnAsync(s, p1.Id, 0);

        // 結果が付く前：次回の受診（d0）の「本日の検査あり」に数え、看護師の読みにも出る
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d0));
        var (nurse, _) = await StaffOfAsync(s.Tenant, Role.Nurse, 51);
        Assert.NotEmpty(await DueTestNamesAsync(nurse, d0));

        await ImportOkAsync(s.Clerk, File([R("NV-1", order, p1.Number, today)]));

        // 結果が付いた後：同じ検査をもう一度採らないよう、数えない（受付一覧の labDueCount・看護師の読みの両方）
        Assert.Equal("ResultAvailable", await ProgressOfAsync(s.Physician, d28, order), ignoreCase: true);
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d0));
        Assert.Empty(await DueTestNamesAsync(nurse, d0));
        var list = await ListAsync(s.Clerk);
        Assert.Equal(0, (int)RowOf(list, d0)!["labDueCount"]!);

        // 結び付けを取り消すと、結果のない指示に戻り、印も戻る（取り違えた結果で印が消えたままにならない）
        var reportId = await ReportIdAsync(new LrCtx(s, m, p1.Id, p1.Number, d28, p1.Id, p1.Number, d28, Guid.Empty, today, order, "", order, ""), "NV-1");
        AssertSuccess(await UnlinkAsync(s.Clerk, reportId, 1, p1.Id));
        Assert.Equal("Ordered", await ProgressOfAsync(s.Physician, d28, order), ignoreCase: true);
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d0));
    }

    [Fact]
    [Trait("Req", "REQ-410-5")]
    [Trait("Hazard", "HZ-501")]
    [Trait("Hazard", "HZ-502")]
    public async Task HZ501_a_result_drawn_at_an_in_between_visit_and_linked_before_the_planned_visit_leaves_no_mark_on_the_planned_visit()
    {
        // D-28 に「次回の受診時」の指示 → D-14 に間の受診（印はここに出る。HZ-502 の今の規則）→ そこで採った結果が D0 の前に結び付く → D0 に印は出ない
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        await SeedSourceAsync(s.Tenant, SourceCode);
        var today = await TodayAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var d28 = await EncounterOnAsync(s, p1.Id, -28);
        var (order, _) = await FinalizedLabAsync(s, m, p1.Id, d28);
        var d14 = await EncounterOnAsync(s, p1.Id, -14);
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d14));
        var collected = DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture).AddDays(-14).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        await ImportOkAsync(s.Clerk, File([R("MID-1", order, p1.Number, today, collected: collected)]));
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d14));
        var d0 = await EncounterOnAsync(s, p1.Id, 0);
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d0));
    }

    // ---------- 推奨3：取り消した指示への結び付けをトリガーが拒む（5.4。外部キーや CHECK ではなく、トリガーの本体を確かめる） ----------

    private async Task<PostgresException?> TryAsync(Guid tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    private const string ManualLink = """
        INSERT INTO orders.lab_result_link (tenant_id, id, report_id, link_no, patient_id, lab_order_id, reviewer_staff_id, method, demographics_version, identity_differ, reason, linked_by, linked_at, request_id)
        VALUES (@t, gen_random_uuid(), @r, 1, @p, @o, @by, 'manual', 1, false, NULL, @by, now(), gen_random_uuid())
        """;

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-001")]
    public async Task DB_a_link_row_to_a_cancelled_order_is_refused_by_the_link_guard_trigger_while_the_same_row_to_a_live_order_passes()
    {
        var c = await LrSetupAsync();
        var reportId = Guid.Parse(await UnmatchedOfAsync(c, "TG-1"));
        var (cancelled, version) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, cancelled, c.P1, c.E1, version)).StatusCode);
        var (draft, _) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        (string, object?)[] Args(string order) =>
            [("t", c.S.Tenant.Id), ("r", reportId), ("p", Guid.Parse(c.P1)), ("o", Guid.Parse(order)), ("by", c.S.ClerkStaffId)];

        // 雛形が正しいこと：生きている確定した指示には入る（外部キー・CHECK を満たす行）
        Assert.Null(await TryAsync(c.S.Tenant.Id, ManualLink, Args(c.O1)));
        // 取り消した指示・確定していない指示は、外部キーと CHECK を満たしていても、トリガーが独自の符号で拒む
        var refused = await TryAsync(c.S.Tenant.Id, ManualLink, Args(cancelled));
        Assert.NotNull(refused);
        Assert.Equal(TriggerGuard, refused!.SqlState);
        var unfinalized = await TryAsync(c.S.Tenant.Id, ManualLink, Args(draft));
        Assert.NotNull(unfinalized);
        Assert.Equal(TriggerGuard, unfinalized!.SqlState);
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-001")]
    public async Task DB_an_unlink_row_that_names_another_patient_than_the_link_is_refused_by_the_composite_foreign_key()
    {
        // 受入テストの DB_a_link_row_whose_patient_differs_… の最後の段は、既に取り消した結び付けに取消を足すため主キーの重複（23505）が先に出る。
        // ここでは、まだ取り消していない結び付けで、別の患者を名乗る取消の行を外部キーが拒むことを確かめる。
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("FK-1", c.O1, c.N1, c.Today)]));
        var link = (Guid)(await ScalarAdminAsync("SELECT l.id FROM orders.lab_result_link l JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id WHERE r.tenant_id = @t AND r.accession_no = 'FK-1'",
            ("t", c.S.Tenant.Id)))!;
        const string Unlink = """
            INSERT INTO orders.lab_result_unlink (tenant_id, link_id, report_id, patient_id, reason, unlinked_by, unlinked_at, request_id)
            SELECT tenant_id, id, report_id, @p, '取消の試験', linked_by, now(), gen_random_uuid() FROM orders.lab_result_link WHERE id = @l
            """;
        var other = await TryAsync(c.S.Tenant.Id, Unlink, ("p", Guid.Parse(c.P2)), ("l", link));
        Assert.NotNull(other);
        Assert.Equal(ForeignKey, other!.SqlState);
        Assert.Null(await TryAsync(c.S.Tenant.Id, Unlink, ("p", Guid.Parse(c.P1)), ("l", link))); // 同じ患者なら入る（雛形の確かめ）
    }

    private async Task<string> UnmatchedOfAsync(LrCtx c, string accession, string orderRef = "", string patientNumber = "", int person = 1)
    {
        await ImportOkAsync(c.S.Clerk, File([R(accession, orderRef, patientNumber, c.Today, person: person)]));
        Assert.NotNull(await ReasonOfAsync(c, accession));
        return await ReportIdAsync(c, accession);
    }

    // ---------- 推奨4：患者番号だけが違う組の並べ（7.4 の違いの印） ----------

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR6_preview_marks_only_the_patient_number_when_only_the_number_differs_and_the_link_then_needs_a_reason()
    {
        var c = await LrSetupAsync();
        // ファイルは P1' の番号、カナ・生年月日・性別は P1 と同じ（同じ読みの別人の番号を書き誤った形）
        var reportId = await UnmatchedOfAsync(c, "NUM-ONLY", "", c.N2, person: 1);
        var preview = await c.S.Clerk.GetAsync($"{Reports}/{reportId}/link-preview?patientId={c.P1}");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var json = (await JsonOf(preview))!;
        Assert.Equal(c.P1, (string)json["patientId"]!);
        var differences = json["differences"]!;
        Assert.True((bool)differences["patientNumber"]!);
        Assert.False((bool)differences["kana"]!);
        Assert.False((bool)differences["birthDate"]!);
        Assert.False((bool)differences["sex"]!);
        // 指示の候補にも「違いあり」が付く（番号の違いだけでも）
        Assert.All(json["orders"]!.AsArray(), o => Assert.True((bool)o!["identityDiffers"]!));
        // 理由なしでは結び付かず、理由があれば identity_differ = true で残る
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkOrderAsync(c, reportId, c.P1, c.O1)).StatusCode);
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant));
        AssertSuccess(await LinkOrderAsync(c, reportId, c.P1, c.O1, reason: "番号の書き誤りを検査会社に電話で確かめた"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t AND report_id = @r AND identity_differ",
            ("t", c.S.Tenant.Id), ("r", Guid.Parse(reportId))));
    }

    // ---------- 患者番号の書き方（6.3 の6。PR #1119 の動作確認 Q1） ----------

    /// <summary>
    /// 画面は患者IDを7桁（先頭を 0 で埋める）で出すので、ファイルが7桁で返ることがある。同じ番号を書き方の違いだけで「違う」にすると、
    /// 正しい患者を選ぶたびに注意が出て、本物の違いが読み飛ばされる（HZ-521）。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-521")]
    [InlineData("own-7-digits", false)]
    [InlineData("own-without-zeros", false)]
    [InlineData("other-7-digits", true)]
    [InlineData("own-with-a-wrong-check-digit", true)]
    public async Task LR6_the_patient_number_is_compared_as_a_number_so_leading_zeros_are_not_a_difference_but_another_or_malformed_number_is(string kind, bool differs)
    {
        var c = await LrSetupAsync();
        var wrongDigit = c.N1[..^1] + (char)('0' + ((c.N1[^1] - '0' + 1) % 10));
        var text = kind switch
        {
            "own-7-digits" => c.N1.PadLeft(7, '0'),
            "own-without-zeros" => c.N1,
            "other-7-digits" => c.N2.PadLeft(7, '0'),
            _ => wrongDigit.PadLeft(7, '0'),
        };
        Assert.Equal(kind == "own-without-zeros", text == c.N1); // 7桁の場合は、番号の文字が本当に違うこと
        var reportId = await UnmatchedOfAsync(c, "NUM-FORM", "", text, person: 1);

        var preview = (await JsonOf(await c.S.Clerk.GetAsync($"{Reports}/{reportId}/link-preview?patientId={c.P1}")))!;
        Assert.Equal(text, (string)preview["subject"]!["patientNumber"]!); // 書かれた文字は変えずに返す
        Assert.Equal(differs, (bool)preview["differences"]!["patientNumber"]!);
        Assert.All(preview["orders"]!.AsArray(), o => Assert.Equal(differs, (bool)o!["identityDiffers"]!));

        var withoutReason = await LinkOrderAsync(c, reportId, c.P1, c.O1);
        if (differs)
        {
            Assert.Equal(HttpStatusCode.BadRequest, withoutReason.StatusCode);
            AssertSuccess(await LinkOrderAsync(c, reportId, c.P1, c.O1, reason: "番号の書き誤りを検査会社に確かめた"));
        }
        else
        {
            AssertSuccess(withoutReason);
        }

        // 結び付けた後の報告（7.7）の違った欄も同じ判定
        var link = (await JsonOf(await c.S.Clerk.GetAsync($"{Reports}/{reportId}")))!["links"]!.AsArray().Single()!;
        Assert.Equal(differs, (bool)link["identityDiffer"]!);
        Assert.Equal(differs ? ["patientNumber"] : [], link["differingFields"]!.AsArray().Select(f => (string)f!));
    }

    // ---------- 受入テストの前提の食い違いで止まる段の、確かめたいことそのもの ----------

    [Fact]
    [Trait("Req", "REQ-602-3")]
    public async Task LR6_after_a_demographics_correction_the_link_with_the_old_version_is_409_patient_demographics_changed_and_nothing_is_written()
    {
        // 受入テストは患者の訂正の応答を 200 と見るが、Patients の訂正は 201 を返す（Patients の試験 Issue87 と同じ）
        var c = await LrSetupAsync();
        var reportId = await UnmatchedOfAsync(c, "K-STALE2");
        var opened = await OpenAsync(c.S.Clerk, c.P1);
        var stale = (string)opened["demographicsVersion"]!["versionId"]!;
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(c.S.Clerk, c.P1, opened, phone: "000-0000-9999", reason: "電話番号の訂正")).StatusCode);
        var before = await RowsAsync(c.S.Tenant);
        await AssertProblemAsync(await LinkAsync(c.S.Clerk, reportId, c.P1, stale, 1, null, c.S.PhysicianStaff.StaffId), HttpStatusCode.Conflict, "patient-demographics-changed");
        Assert.Equal(before, await RowsAsync(c.S.Tenant));
        var otherVersion = await DemographicsVersionOfAsync(c.S.Clerk, c.P2);
        var wrong = await LinkAsync(c.S.Clerk, reportId, c.P1, otherVersion, 1, null, c.S.PhysicianStaff.StaffId);
        Assert.True(wrong.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.NotFound);
        Assert.Equal(before, await RowsAsync(c.S.Tenant));
        // 今の版なら結び付く
        AssertSuccess(await LinkAsync(c.S.Clerk, reportId, c.P1, await DemographicsVersionOfAsync(c.S.Clerk, c.P1), 1, null, c.S.PhysicianStaff.StaffId));
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public async Task source_admin_can_deactivate_a_source_and_its_files_are_refused_with_source_inactive_and_nothing_is_stored()
    {
        // 受入テストは所有者の接続で医療機関を設定せずに UPDATE するため、行の分離（FORCE ROW LEVEL SECURITY）で0行になり、外れない
        var c = await LrSetupAsync();
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 52);
        var create = await admin.PostAsync("/api/admin/lab-result-sources", new JsonObject { ["code"] = "LABY", ["name"] = "架空検査所", ["format"] = "zero-fictional-v1", ["active"] = true });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var sourceId = (string)(await JsonOf(create))!["sourceId"]!;
        var off = await admin.SendAsync(HttpMethod.Put, $"/api/admin/lab-result-sources/{sourceId}", new JsonObject { ["name"] = "架空検査所", ["active"] = false });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await c.S.Clerk.SendAsync(HttpMethod.Put, $"/api/admin/lab-result-sources/{sourceId}", new JsonObject { ["name"] = "x", ["active"] = true })).StatusCode);
        var inactive = await ImportAsync(c.S.Clerk, File([R("SRC-1", "", "", c.Today)], source: "LABY"));
        Assert.Equal(HttpStatusCode.BadRequest, inactive.Status);
        Assert.Equal("source-inactive", CodeOf(inactive));
        Assert.Equal(0, (await RowsAsync(c.S.Tenant)).Reports);
        Assert.Equal(1, await AuditCountAsync(c.S.Tenant, "lab_result.import_rejected"));
    }

    [Fact]
    [Trait("Req", "REQ-601-3")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR2_a_patient_number_that_exists_only_in_another_clinic_is_patient_not_found_and_an_order_of_another_clinic_is_order_not_found()
    {
        // 患者番号は医療機関ごとに 1 から振るので、別の医療機関の最初の患者の番号はこちらの P1 と同じになる（受入テストの U06 はこの前提で P1 に結び付く）。
        // ここでは、こちらにない番号（別の医療機関の3人目）で確かめる。
        var c = await LrSetupAsync();
        var other = await SetUpReceptionAsync("kakuu-03", "架空第三クリニック");
        var first = await RegisterOkAsync(other.Clerk, Person(11));
        Assert.Equal(c.N1, first.Number); // 受入テストの U06 の前提が成り立たないこと（番号は医療機関ごと）
        await RegisterOkAsync(other.Clerk, Person(12));
        var third = await RegisterOkAsync(other.Clerk, Person(13));
        var otherMaster = await SeedLabMasterAsync(other.Tenant);
        var otherEncounter = await CreateOkAsync(other.Clerk, CreateBody(third.Id, other));
        var (otherOrder, _) = await FinalizedLabAsync(other, otherMaster, third.Id, otherEncounter);
        Assert.NotEqual(c.N1, third.Number);
        Assert.NotEqual(c.N2, third.Number);

        var body = await ImportOkAsync(c.S.Clerk, File([
            R("XT-1", c.O1, third.Number, c.Today, person: 13),
            R("XT-2", otherOrder, c.N1, c.Today),
        ]));
        Assert.Equal(0, (int)body["linkedCount"]!);
        Assert.Equal("patient-not-found", await ReasonOfAsync(c, "XT-1"));
        Assert.Equal("order-not-found", await ReasonOfAsync(c, "XT-2"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t", ("t", other.Tenant.Id)));
    }

    [Theory]
    [Trait("Req", "REQ-601-1")]
    [InlineData("invalid-utf8")]
    [InlineData("trailer-count")]
    [InlineData("source-unknown")]
    [InlineData("value-with-exponent")]
    [InlineData("bidi-override-in-name")]
    public async Task LR4_a_rejected_file_changes_nothing_and_is_audited_once_without_names_or_values_in_the_audit_row(string kind)
    {
        // 受入テストの LR4_broken_… は監査の行の detail の列を読むが、audit.audit_entry にその列はない。ここでは行の、値を書きうる列をすべて文字にして見る
        // （時刻の列は外す。行の時刻 10:58:18.157787 の中に 8.15 が現れて落ちた。#726）。
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("B-0", c.O1, c.N1, c.Today)]));
        var good = R("B-1", c.O2, c.N2, c.Today, person: 2, value: "8.15");
        var bytes = kind switch
        {
            "invalid-utf8" => [.. File([good]), 0xC3, 0x28],
            "trailer-count" => File([good], trailer: 2),
            "source-unknown" => File([good], source: "NOPE"),
            "value-with-exponent" => File([R("B-1", c.O2, c.N2, c.Today, person: 2, value: "1e3")]),
            "bidi-override-in-name" => File([R("B-1", c.O2, c.N2, c.Today, person: 2, name: "架空\u202E太郎")]),
            _ => throw new InvalidOperationException(kind),
        };
        var rows = await RowsAsync(c.S.Tenant);
        var rejectedBefore = await AuditCountAsync(c.S.Tenant, "lab_result.import_rejected");

        var result = await ImportAsync(c.S.Clerk, bytes);

        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
        Assert.False(string.IsNullOrEmpty(CodeOf(result)));
        Assert.Equal(rows, await RowsAsync(c.S.Tenant));
        Assert.Equal(rejectedBefore + 1, await AuditCountAsync(c.S.Tenant, "lab_result.import_rejected"));
        var audit = await ValueColumnsTextAsync("audit.audit_entry",
            "x.tenant_id = @t AND x.chain_kind = 'audit' AND x.action = 'lab_result.import_rejected'", ("t", c.S.Tenant.Id));
        Assert.NotEqual("", audit);
        Assert.DoesNotContain("架空", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("8.15", IdentifierNoise.StripTimingFractions(audit), StringComparison.Ordinal);
    }
    // ---------- レビューの必須の直し：拒んだ取り込みの理由（設計メモ 5.5・8節。コードレビュー必須2） ----------

    private sealed record RejectionRow(string Code, int? Line, string? Field, string? AccessionNo, int? FileSize, int ShaLength);

    private async Task<RejectionRow> RejectionPointedByLastAuditAsync(TestTenant tenant)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT r.code, r.line_no, r.field_name, r.accession_no, r.file_size, coalesce(octet_length(r.file_sha256), 0)
            FROM audit.audit_entry e
            JOIN orders.lab_result_import_rejection r ON r.tenant_id = e.tenant_id AND r.id = e.target_id
            WHERE e.tenant_id = @t AND e.chain_kind = 'audit' AND e.action = 'lab_result.import_rejected' AND e.target_type = 'lab_result_import_rejection'
            ORDER BY e.chain_seq DESC LIMIT 1
            """, connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct), "監査の拒否の行が、拒んだ取り込みの行を指していない");
        return new RejectionRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.GetInt32(5));
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    [Trait("Req", "REQ-601-6")]
    [Trait("Hazard", "HZ-523")]
    public async Task LR4_the_rejection_code_line_field_accession_and_file_hash_are_kept_in_the_rejection_row_that_the_audit_entry_points_to()
    {
        var c = await LrSetupAsync();

        // 欄の誤り：符号・行・欄・ファイルの大きさと要約値が残る
        var badField = File([R("RJ-1", c.O1, c.N1, c.Today, value: "1e3")]);
        Assert.Equal("field-invalid", CodeOf(await ImportAsync(c.S.Clerk, badField)));
        var field = await RejectionPointedByLastAuditAsync(c.S.Tenant);
        Assert.Equal(new RejectionRow("field-invalid", 2, "value", null, badField.Length, 32), field);

        // 検査会社の訂正で識別の欄が変わった（report-identity-changed。#534 の lab-results-review.md 6.4 が report-changed を置き換えた）：
        // どの受付番号のどの欄か、が残る（訂正の連絡を検査会社に求めるべきかを後から見分ける）
        await ImportOkAsync(c.S.Clerk, File([R("RJ-2", c.O1, c.N1, c.Today, value: "7.1")]));
        var changed = File([R("RJ-2", c.O1, c.N1, c.Today, value: "7.2", sex: "F")], batch: "B-0002");
        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(c.S.Clerk, changed)));
        var report = await RejectionPointedByLastAuditAsync(c.S.Tenant);
        Assert.Equal(new RejectionRow("report-identity-changed", 2, "sex", "RJ-2", changed.Length, 32), report);

        // 上限を超えるファイル：読むのを途中でやめるので、大きさと要約値は無い（符号だけで file-too-large と見分けられる）
        var huge = new byte[1_048_576 + 1];
        Array.Fill(huge, (byte)'a');
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await ImportRawAsync(c.S.Clerk, huge)).StatusCode);
        Assert.Equal(new RejectionRow("file-too-large", null, null, null, null, 0), await RejectionPointedByLastAuditAsync(c.S.Tenant));

        // 拒否の行は追記だけで、ファイルの名前・氏名・値を持たない
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM orders.lab_result_import_rejection WHERE tenant_id = @t", ("t", c.S.Tenant.Id)));
        // UUID と要約値（bytea）の16進の並びに 1e3 が偶然現れうるので、値を書きうる列だけを見る（#726）
        var rows = await ValueColumnsTextAsync("orders.lab_result_import_rejection", "x.tenant_id = @t", ("t", c.S.Tenant.Id));
        Assert.DoesNotContain("架空", rows, StringComparison.Ordinal);
        Assert.DoesNotContain("result-0001", rows, StringComparison.Ordinal);
        Assert.DoesNotContain("1e3", rows, StringComparison.Ordinal);
    }

    // ---------- レビューの必須の直し：採取日が選んだ指示の診療日より前（設計メモ 6.3 の6。臨床安全レビュー必須1、HZ-501） ----------

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "REQ-601-7")]
    [Trait("Hazard", "HZ-501")]
    [Trait("Hazard", "HZ-525")]
    public async Task LR6_a_report_collected_before_the_chosen_order_date_is_marked_in_the_preview_and_needs_a_reason_to_link_to_that_order()
    {
        // D-28 に「次回の受診時 HbA1c」の指示。D-30 に採った報告（指示の識別子なし）が届き、照合できなかった一覧に入る。
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        await SeedSourceAsync(s.Tenant, SourceCode);
        var today = await TodayAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var d28 = await EncounterOnAsync(s, p1.Id, -28);
        var (order, _) = await FinalizedLabAsync(s, m, p1.Id, d28);
        var d0 = await EncounterOnAsync(s, p1.Id, 0);
        var c = new LrCtx(s, m, p1.Id, p1.Number, d28, p1.Id, p1.Number, d28, Guid.Empty, today, order, "", order, "");
        string Day(int offset) =>
            DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture).AddDays(offset).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        await ImportOkAsync(s.Clerk, File([
            R("OLD-1", "", p1.Number, today, collected: Day(-30), reported: Day(-29)),
            R("SAME-1", "", p1.Number, today, collected: Day(-28), reported: Day(-27)),
        ]));
        var before = await ReportIdAsync(c, "OLD-1");
        var sameDay = await ReportIdAsync(c, "SAME-1");

        // 並べ：その指示の候補に「指示より前に採った」の印と違いの印が付く
        var preview = (await JsonOf(await s.Clerk.GetAsync($"{Reports}/{before}/link-preview?patientId={p1.Id}")))!;
        var candidate = preview["orders"]!.AsArray().Single(o => (string)o!["labOrderId"]! == order)!;
        Assert.True((bool)candidate["collectedBeforeOrder"]!);
        Assert.True((bool)candidate["identityDiffers"]!);

        // 理由なしは 400 link-reason-required で何も書かれず、指示は結果なしのまま、次回の受診の「本日の検査あり」も残る
        await AssertProblemAsync(await LinkOrderAsync(c, before, p1.Id, order), HttpStatusCode.BadRequest, "link-reason-required");
        Assert.Equal(0, await LiveLinksAsync(s.Tenant));
        Assert.Equal("Ordered", await ProgressOfAsync(s.Physician, d28, order), ignoreCase: true);
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d0));

        // 理由つきは通り、違った欄に collectedOn が入り、identity_differ = true で残る
        var linked = await LinkOrderAsync(c, before, p1.Id, order, reason: "指示の前の採血を医師が指示の結果として扱うと決めた");
        AssertSuccess(linked);
        var linkedJson = (await JsonOf(linked))!;
        Assert.True((bool)linkedJson["identityDiffer"]!);
        Assert.Contains("collectedOn", linkedJson["differingFields"]!.AsArray().Select(f => (string)f!));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE tenant_id = @t AND report_id = @r AND identity_differ",
            ("t", s.Tenant.Id), ("r", Guid.Parse(before))));

        // 採取日＝指示の診療日は違いにならない（自動の照合の規則11と同じ境界）。指示を選ばなければ比べない。
        AssertSuccess(await UnlinkAsync(s.Clerk, before, 1, p1.Id));
        var samePreview = (await JsonOf(await s.Clerk.GetAsync($"{Reports}/{sameDay}/link-preview?patientId={p1.Id}")))!;
        var sameCandidate = samePreview["orders"]!.AsArray().Single(o => (string)o!["labOrderId"]! == order)!;
        Assert.False((bool)sameCandidate["collectedBeforeOrder"]!);
        Assert.False((bool)sameCandidate["identityDiffers"]!);
        AssertSuccess(await LinkOrderAsync(c, sameDay, p1.Id, order));
        AssertSuccess(await LinkNoOrderAsync(c, before, p1.Id, expectedLinkNo: 2));
    }
}
