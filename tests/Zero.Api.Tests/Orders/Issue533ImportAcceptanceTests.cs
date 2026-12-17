using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の取り込みと自動の照合（#533、リスクA）の受入試験。実装より先に qa が書いた。設計メモ 10.1 の LR-1〜LR-5・LR-10・LR-14・LR-16・LR-17。
/// 受入条件：結果ごとに項目・値・単位・基準範囲・採取日・報告日・検査会社が残る／指示の識別子と患者番号の両方が合ったときだけ結び付く／
/// 同じファイルは二つにならない／壊れた・上限超えのファイルは何も変えずに拒む／全部か無しか／取り込む日の境界／照合できなかった一覧が埋もれない。
/// </summary>
public sealed class Issue533ImportAcceptanceTests : Issue533LabResultTestBase
{
    // ---------- LR-1 ----------

    [Fact]
    [Trait("Req", "REQ-601-1")]
    [Trait("Req", "REQ-601-2")]
    public async Task LR1_import_keeps_item_value_text_and_number_unit_reference_dates_and_source_and_round_trips_7_40_minus_0_5_and_empty_unit()
    {
        var c = await LrSetupAsync();
        var file = File([
            R("A-1", c.O1, c.N1, c.Today, item: "HBA1C", value: "7.40", unit: "%", low: "4.6", high: "6.2", flag: "H"),
            R("A-1", c.O1, c.N1, c.Today, item: "TEXT1", itemName: "尿蛋白", kind: "T", value: "(-)", unit: "", low: "", high: "", refText: "(-)"),
            R("A-1", c.O1, c.N1, c.Today, item: "NEG", itemName: "架空の差", value: "-0.5", unit: "", low: "", high: ""),
        ]);
        var body = await ImportOkAsync(c.S.Clerk, file);
        Assert.Equal(3, (int)body["resultRowCount"]!);
        Assert.Equal(1, (int)body["reportCount"]!);
        Assert.Equal(1, (int)body["linkedCount"]!);

        Assert.Equal("7.40", (string)(await ScalarAdminAsync("SELECT value_text FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'HBA1C'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal(7.40m, (decimal)(await ScalarAdminAsync("SELECT value_numeric FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'HBA1C'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal(-0.5m, (decimal)(await ScalarAdminAsync("SELECT value_numeric FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'NEG'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal("", (string)(await ScalarAdminAsync("SELECT unit FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'NEG'", ("t", c.S.Tenant.Id)))!); // NULL でなく空
        Assert.Equal("%", (string)(await ScalarAdminAsync("SELECT unit FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'HBA1C'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal("H", (string)(await ScalarAdminAsync("SELECT lab_flag FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'HBA1C'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal("text", (string)(await ScalarAdminAsync("SELECT value_kind FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'TEXT1'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal(4.6m, (decimal)(await ScalarAdminAsync("SELECT reference_low FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'HBA1C'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal(c.Today, (string)(await ScalarAdminAsync("SELECT collected_on::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = 'A-1'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal(c.Today, (string)(await ScalarAdminAsync("SELECT reported_on::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = 'A-1'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal(c.S.Tenant.Id, (Guid)(await ScalarAdminAsync("SELECT s.tenant_id FROM orders.lab_report r JOIN orders.lab_result_source s ON s.tenant_id = r.tenant_id AND s.id = r.source_id WHERE r.tenant_id = @t AND r.accession_no = 'A-1' AND s.code = 'LABX'", ("t", c.S.Tenant.Id)))!);
        Assert.Equal(1, await AuditCountAsync(c.S.Tenant, "lab_result.imported"));
    }

    // ---------- LR-2 ----------

    [Fact]
    [Trait("Req", "REQ-601-3")]
    [Trait("Hazard", "HZ-001")]
    public async Task LR2_only_a_report_whose_order_ref_and_patient_number_both_match_links_automatically_and_P1_order_with_P1prime_number_links_to_neither()
    {
        var c = await LrSetupAsync();
        var file = File([
            R("OK-1", c.O1, c.N1, c.Today),
            R("X-P1-ORDER-P2-NO", c.O1, c.N2, c.Today, person: 2), // P1 の指示の識別子に P1' の患者番号（HZ-001 の型）
            R("X-P2-ORDER-P1-NO", c.O2, c.N1, c.Today),
        ]);
        var body = await ImportOkAsync(c.S.Clerk, file);
        Assert.Equal(1, (int)body["linkedCount"]!);
        Assert.Equal(2, (int)body["unmatchedCount"]!);
        Assert.Equal("patient-order-mismatch", await ReasonOfAsync(c, "X-P1-ORDER-P2-NO"));
        Assert.Equal("patient-order-mismatch", await ReasonOfAsync(c, "X-P2-ORDER-P1-NO"));
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant));
        foreach (var accession in new[] { "X-P1-ORDER-P2-NO", "X-P2-ORDER-P1-NO" })
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id WHERE r.tenant_id = @t AND r.accession_no = @a", ("t", c.S.Tenant.Id), ("a", accession)));
        var auto = await CountAsync("SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_report r ON r.tenant_id = l.tenant_id AND r.id = l.report_id WHERE r.tenant_id = @t AND r.accession_no = 'OK-1' AND l.method = 'auto' AND l.link_no = 1 AND l.patient_id = @p AND l.lab_order_id = @o AND NOT l.identity_differ AND l.reviewer_staff_id = @d",
            ("t", c.S.Tenant.Id), ("p", Guid.Parse(c.P1)), ("o", Guid.Parse(c.O1)), ("d", c.S.PhysicianStaff.StaffId));
        Assert.Equal(1, auto); // 確認する医師は指示の書き手
        Assert.Equal(1, await AuditCountAsync(c.S.Tenant, "lab_report.auto_linked"));
    }

    [Fact]
    [Trait("Req", "REQ-601-3")]
    public async Task LR2_each_rule_1_to_11_puts_the_report_in_the_unmatched_list_with_its_own_reason()
    {
        var c = await LrSetupAsync();
        // 別の医療機関の指示・患者（見えてはいけない。存在を漏らさず order-not-found・patient-not-found になる）
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherMaster = await SeedLabMasterAsync(other.Tenant);
        // 患者番号は医療機関ごとに1から振る。こちらの医療機関にない番号（3番）の患者を、別の医療機関に作る
        // （1番だと、こちらの P1 と番号も氏名・生年月日も同じになり、正しく自動で結び付くため）
        await RegisterOkAsync(other.Clerk, Person(11));
        await RegisterOkAsync(other.Clerk, Person(12));
        var otherPatient = await RegisterOkAsync(other.Clerk, Person(3));
        Assert.NotEqual(c.N1, otherPatient.Number);
        Assert.NotEqual(c.N2, otherPatient.Number);
        var otherEncounter = await CreateOkAsync(other.Clerk, CreateBody(otherPatient.Id, other));
        var (otherOrder, _) = await FinalizedLabAsync(other, otherMaster, otherPatient.Id, otherEncounter);
        // 下書きだけの指示（8）と、取消した指示（9）
        var (draft, _) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        var (cancelled, cancelledVersion) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, cancelled, c.P1, c.E1, cancelledVersion)).StatusCode);
        var yesterday = Iso(c.Today, -1);
        var rows = new[]
        {
            R("U01", "", c.N1, c.Today),
            R("U02", "not-a-guid", c.N1, c.Today),
            R("U03", c.O1, "", c.Today),
            R("U04", c.O1, "ZZZ-0", c.Today),
            R("U05", Guid.NewGuid().ToString(), c.N1, c.Today),
            R("U06", c.O1, otherPatient.Number, c.Today),
            R("U07", c.O1, c.N2, c.Today, person: 2),
            R("U08", draft, c.N1, c.Today),
            R("U09", cancelled, c.N1, c.Today),
            R("U10", c.O1, c.N1, c.Today, birth: "1990-01-01"),
            R("U11", c.O1, c.N1, c.Today, collected: yesterday),
            R("U12", otherOrder, c.N1, c.Today),
        };
        var body = await ImportOkAsync(c.S.Clerk, File(rows));
        Assert.Equal(0, (int)body["linkedCount"]!);
        Assert.Equal(12, (int)body["unmatchedCount"]!);
        var expected = new Dictionary<string, string>
        {
            ["U01"] = "no-order-ref", ["U02"] = "order-ref-invalid", ["U03"] = "patient-number-missing", ["U04"] = "patient-number-invalid",
            ["U05"] = "order-not-found", ["U06"] = "patient-not-found", ["U07"] = "patient-order-mismatch", ["U08"] = "order-not-finalized",
            ["U09"] = "order-cancelled", ["U10"] = "demographics-mismatch", ["U11"] = "collected-before-order", ["U12"] = "order-not-found",
        };
        foreach (var (accession, reason) in expected) Assert.Equal(reason, await ReasonOfAsync(c, accession));
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant));
        Assert.Equal(12, (int)(await UnmatchedAsync(c.S.Clerk))["totalCount"]!);
        // 別の医療機関の側には何も入らない
        Assert.Equal(0, (await RowsAsync(other.Tenant)).Reports);
    }

    [Theory]
    [Trait("Req", "REQ-601-3")]
    [InlineData("M", true)]   // M ↔ male だけが通る（6.2 の性別の対応）
    [InlineData("F", false)]
    [InlineData("U", false)]
    public async Task LR2_sex_pairs_only_M_male_and_F_female_pass_and_other_pairs_are_demographics_mismatch(string fileSex, bool links)
    {
        var c = await LrSetupAsync(); // 患者は male
        var body = await ImportOkAsync(c.S.Clerk, File([R("S1", c.O1, c.N1, c.Today, sex: fileSex)]));
        Assert.Equal(links ? 1 : 0, (int)body["linkedCount"]!);
        Assert.Equal(links ? null : "demographics-mismatch", await ReasonOfAsync(c, "S1"));
    }

    // ---------- LR-3 ----------

    [Fact]
    [Trait("Req", "REQ-601-6")]
    public async Task LR3_the_same_file_twice_is_200_alreadyImported_and_no_row_changes_a_file_with_old_and_new_reports_adds_only_the_new_ones()
    {
        var c = await LrSetupAsync();
        var first = File([R("D-1", c.O1, c.N1, c.Today)]);
        await ImportOkAsync(c.S.Clerk, first);
        var rows = await RowsAsync(c.S.Tenant);
        var again = await ImportAsync(c.S.Clerk, first);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.True((bool)again.Body!["alreadyImported"]!);
        Assert.Equal(rows, await RowsAsync(c.S.Tenant));
        var second = await ImportOkAsync(c.S.Clerk, File([R("D-1", c.O1, c.N1, c.Today), R("D-2", c.O2, c.N2, c.Today, person: 2)]));
        Assert.Equal(1, (int)second["newReportCount"]!);
        Assert.Equal(1, (int)second["duplicateReportCount"]!);
        var after = await RowsAsync(c.S.Tenant);
        Assert.Equal(2, after.Reports);
        Assert.Equal(2, after.Results);
        Assert.Equal(2, after.Imports);
    }

    [Fact]
    [Trait("Req", "REQ-601-6")]
    public async Task LR3_same_accession_with_a_changed_identity_rejects_the_whole_file_and_nothing_enters_but_a_reordered_same_report_is_not_a_change()
    {
        var c = await LrSetupAsync();
        var two = new[] { R("E-1", c.O1, c.N1, c.Today, item: "HBA1C"), R("E-1", c.O1, c.N1, c.Today, item: "FPG", itemName: "空腹時血糖", value: "110", unit: "mg/dL", low: "70", high: "109") };
        await ImportOkAsync(c.S.Clerk, File(two));
        var before = await RowsAsync(c.S.Tenant);
        // 行の順だけを入れ替えた送り直し＋同じファイルの別の新しい報告：変更ではない
        var reordered = await ImportOkAsync(c.S.Clerk, File([two[1], two[0], R("E-2", c.O2, c.N2, c.Today, person: 2)]));
        Assert.Equal(1, (int)reordered["duplicateReportCount"]!);
        Assert.Equal(1, (int)reordered["newReportCount"]!);
        before = await RowsAsync(c.S.Tenant);
        // 識別の欄（性別）が違う訂正。同じファイルのほかの新しい報告も入らない（全部か無しか）。値だけが違う訂正は #534 から訂正として受ける
        // （lab-results-review.md 6.4 が report-changed を置き換えた。値の訂正の受け方は Issue534 の LV-5・LV-6）
        var changed = await ImportAsync(c.S.Clerk, File([R("E-3", c.O2, c.N2, c.Today, person: 2), R("E-1", c.O1, c.N1, c.Today, item: "HBA1C", value: "9.90", sex: "F"),
            two[1].Replace(",M,", ",F,", StringComparison.Ordinal)]));
        Assert.Equal(HttpStatusCode.BadRequest, changed.Status);
        Assert.Equal("report-identity-changed", CodeOf(changed));
        Assert.Equal(before, await RowsAsync(c.S.Tenant));
        Assert.Equal("7.40", (string)(await ScalarAdminAsync("SELECT value_text FROM orders.lab_result WHERE tenant_id = @t AND item_code = 'HBA1C' AND report_id = (SELECT id FROM orders.lab_report WHERE tenant_id = @t AND accession_no = 'E-1')", ("t", c.S.Tenant.Id)))!);
    }

    // ---------- LR-4 ----------

    public static TheoryData<string> BrokenFiles => new()
    {
        "invalid-utf8", "no-trailer", "trailer-count", "cut-in-the-middle", "unknown-format", "field-count", "empty-line", "too-many-rows", "line-too-long",
        "source-unknown", "unsupported-version", "bad-date", "future-report-date", "value-with-exponent", "fullwidth-digit", "bidi-override-in-name", "two-boms",
    };

    [Theory]
    [Trait("Req", "REQ-601-1")]
    [MemberData(nameof(BrokenFiles))]
    public async Task LR4_broken_or_wrong_format_or_over_limit_files_are_rejected_with_a_code_and_nothing_changes_and_the_rejection_is_audited(string kind)
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("B-0", c.O1, c.N1, c.Today)])); // 結果ありの指示が1件ある状態で、変わらないことを見る
        var good = R("B-1", c.O2, c.N2, c.Today, person: 2);
        var bytes = kind switch
        {
            "invalid-utf8" => [.. File([good]), 0xC3, 0x28],
            "no-trailer" => File([good], trailerLine: false),
            "trailer-count" => File([good], trailer: 2),
            "cut-in-the-middle" => File([good])[..^8],
            "unknown-format" => Encoding.UTF8.GetBytes($"H,XXX,1,LABX,B,2026-12-12T09:00:00+09:00\n{good}\nT,1\n"),
            "unsupported-version" => Encoding.UTF8.GetBytes($"H,ZLR,2,LABX,B,2026-12-12T09:00:00+09:00\n{good}\nT,1\n"),
            "field-count" => File([good + ",extra"]),
            "empty-line" => File([good, "", good.Replace("B-1", "B-2", StringComparison.Ordinal)], trailer: 2),
            "too-many-rows" => File(ManyRows(c, 1000, 5, extra: 1)),
            "line-too-long" => File([R("B-1", c.O2, c.N2, c.Today, person: 2, itemName: new string('あ', 60), refText: new string('x', 60)) + "," + new string('y', 2000)]),
            "source-unknown" => File([good], source: "NOPE"),
            "bad-date" => File([R("B-1", c.O2, c.N2, c.Today, person: 2, collected: "2026-13-40")]),
            "future-report-date" => File([R("B-1", c.O2, c.N2, c.Today, person: 2, reported: Iso(c.Today, 1))]),
            "value-with-exponent" => File([R("B-1", c.O2, c.N2, c.Today, person: 2, value: "1e3")]),
            "fullwidth-digit" => File([R("B-1", c.O2, c.N2, c.Today, person: 2, value: "７.4")]),
            "bidi-override-in-name" => File([R("B-1", c.O2, c.N2, c.Today, person: 2, name: "架空\u202E太郎")]),
            "two-boms" => [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. File([good])],
            _ => throw new InvalidOperationException(kind),
        };
        var rows = await RowsAsync(c.S.Tenant);
        var progressBefore = await ProgressOfAsync(c.S.Physician, c.E2, c.O2);
        var rejectedBefore = await AuditCountAsync(c.S.Tenant, "lab_result.import_rejected");

        var result = await ImportAsync(c.S.Clerk, bytes);

        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
        Assert.False(string.IsNullOrEmpty(CodeOf(result)), "拒否の符号が応答にない");
        Assert.Equal(rows, await RowsAsync(c.S.Tenant));
        Assert.Equal(progressBefore, await ProgressOfAsync(c.S.Physician, c.E2, c.O2));
        Assert.Equal((int)(await UnmatchedAsync(c.S.Clerk))["totalCount"]!, await CountAsync("SELECT count(*) FROM orders.lab_report WHERE tenant_id = @t AND initial_outcome = 'unmatched'", ("t", c.S.Tenant.Id)));
        Assert.Equal(rejectedBefore + 1, await AuditCountAsync(c.S.Tenant, "lab_result.import_rejected"));
        Assert.DoesNotContain("架空", await AuditBodiesAsync(c.S.Tenant, "lab_result.import_rejected")); // 氏名・値は監査に入れない
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public async Task LR4_expected_codes_for_representative_breakages()
    {
        var c = await LrSetupAsync();
        var good = R("C-1", c.O2, c.N2, c.Today, person: 2);
        Assert.Equal("trailer-missing", CodeOf(await ImportAsync(c.S.Clerk, File([good], trailerLine: false))));
        Assert.Equal("trailer-count-mismatch", CodeOf(await ImportAsync(c.S.Clerk, File([good], trailer: 2))));
        Assert.Equal("encoding-invalid", CodeOf(await ImportAsync(c.S.Clerk, [.. File([good]), 0xC3, 0x28])));
        Assert.Equal("field-count", CodeOf(await ImportAsync(c.S.Clerk, File([good + ",x"]))));
        Assert.Equal("empty-line", CodeOf(await ImportAsync(c.S.Clerk, File([good, ""], trailer: 1))));
        Assert.Equal("format-unknown", CodeOf(await ImportAsync(c.S.Clerk, Encoding.UTF8.GetBytes($"H,XXX,1,LABX,B,2026-12-12T09:00:00+09:00\n{good}\nT,1\n"))));
        Assert.Equal("format-version-unsupported", CodeOf(await ImportAsync(c.S.Clerk, Encoding.UTF8.GetBytes($"H,ZLR,2,LABX,B,2026-12-12T09:00:00+09:00\n{good}\nT,1\n"))));
        Assert.Equal("source-unknown", CodeOf(await ImportAsync(c.S.Clerk, File([good], source: "NOPE"))));
        var wrongField = await ImportAsync(c.S.Clerk, File([R("C-1", c.O2, c.N2, c.Today, person: 2, value: "1e3")]));
        Assert.Equal("field-invalid", CodeOf(wrongField));
        Assert.Equal(2, (int)wrongField.Body!["line"]!); // 行の番号（見出し行が1行目）
        Assert.False(string.IsNullOrEmpty((string?)wrongField.Body["field"]));
        Assert.DoesNotContain("1e3", wrongField.Body.ToJsonString()); // 値は返さない
        Assert.Equal("line-too-long", CodeOf(await ImportAsync(c.S.Clerk, File([good + "," + new string('y', 2000)]))));
        Assert.Equal("too-many-rows", CodeOf(await ImportAsync(c.S.Clerk, File(ManyRows(c, 1000, 5, extra: 1)))));
        Assert.Equal("too-many-reports", CodeOf(await ImportAsync(c.S.Clerk, File(ManyRows(c, 1001, 1)))));
        Assert.Equal("report-inconsistent", CodeOf(await ImportAsync(c.S.Clerk, File([good, R("C-1", c.O2, c.N2, c.Today, person: 1, item: "FPG")]))));
        Assert.Equal("duplicate-item", CodeOf(await ImportAsync(c.S.Clerk, File([good, good]))));
        Assert.Equal(0, (await RowsAsync(c.S.Tenant)).Reports);
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public async Task LR4_a_file_over_1_MiB_is_413_before_anything_is_stored_an_empty_file_is_400_and_exactly_5000_rows_is_accepted()
    {
        var c = await LrSetupAsync();
        var rows = await RowsAsync(c.S.Tenant);
        var huge = new byte[1_048_576 + 1];
        Array.Fill(huge, (byte)'a');
        var tooBig = await ImportRawAsync(c.S.Clerk, huge);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.StatusCode);
        Assert.Equal("file-too-large", (string?)(await JsonOf(tooBig))?["code"]);
        var empty = await ImportAsync(c.S.Clerk, []);
        Assert.Equal(HttpStatusCode.BadRequest, empty.Status);
        Assert.Equal("file-empty", CodeOf(empty));
        Assert.Equal(rows, await RowsAsync(c.S.Tenant));
        Assert.Equal(2, await AuditCountAsync(c.S.Tenant, "lab_result.import_rejected")); // 413 も 400 も拒否の記録が残る
        // 上限ちょうどは通る
        var boundary = await ImportOkAsync(c.S.Clerk, File(ManyRows(c, 1000, 5)));
        Assert.Equal(5000, (int)boundary["resultRowCount"]!);
        Assert.Equal(1000, (int)boundary["reportCount"]!);
    }

    private static string[] ManyRows(LrCtx c, int reports, int itemsPerReport, int extra = 0)
    {
        var rows = new List<string>();
        for (var i = 0; i < reports; i++)
            for (var k = 0; k < itemsPerReport + (i == 0 ? extra : 0); k++)
                rows.Add(R($"M{i:D4}", "", "", c.Today, item: $"I{k}", itemName: "項目", value: "1.0", unit: "", low: "", high: ""));
        return [.. rows];
    }

    private async Task<string> AuditBodiesAsync(TestTenant tenant, string action) =>
        (string?)await ScalarAdminAsync("SELECT coalesce(string_agg(e::text, ' '), '') FROM audit.audit_entry e WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a", ("t", tenant.Id), ("a", action)) ?? "";

    // ---------- LR-5 全部か無しか ----------

    [Fact]
    [Trait("Req", "REQ-601-5")]
    public async Task LR5_when_the_last_report_fails_to_save_the_earlier_reports_of_the_same_file_are_not_stored_and_a_retry_stores_everything()
    {
        var c = await LrSetupAsync();
        var file = File([R("T-1", c.O1, c.N1, c.Today), R("T-2", c.O2, c.N2, c.Today, person: 2)]);
        // 試験用の差し込み：P1' への結び付けの書き込みで失敗させる（最後の報告の結び付けで DB の失敗を起こす）
        await ExecOwnerAsync($"""
            CREATE OR REPLACE FUNCTION orders.zz_lr5_fail() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW.patient_id = '{c.P2}'::uuid THEN RAISE EXCEPTION 'lr5 injected failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER zz_lr5_fail BEFORE INSERT ON orders.lab_result_link FOR EACH ROW EXECUTE FUNCTION orders.zz_lr5_fail();
            """);
        var before = await RowsAsync(c.S.Tenant);
        var failed = await ImportRawAsync(c.S.Clerk, file);
        Assert.True((int)failed.StatusCode >= 500 || failed.StatusCode == HttpStatusCode.ServiceUnavailable, $"失敗のはずが {(int)failed.StatusCode}");
        Assert.Equal(before, await RowsAsync(c.S.Tenant));
        Assert.Equal("Ordered", await ProgressOfAsync(c.S.Physician, c.E1, c.O1));

        await ExecOwnerAsync("DROP TRIGGER zz_lr5_fail ON orders.lab_result_link; DROP FUNCTION orders.zz_lr5_fail();");
        var retry = await ImportOkAsync(c.S.Clerk, file); // 「既に取り込み済み」でなく、新しく入る
        Assert.Equal(2, (int)retry["newReportCount"]!);
        var after = await RowsAsync(c.S.Tenant);
        Assert.Equal(1, after.Imports);
        Assert.Equal(2, after.Reports);
        Assert.Equal(2, after.Links);
    }

    private async Task ExecOwnerAsync(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // ---------- LR-10 ----------

    [Fact]
    [Trait("Req", "REQ-601-7")]
    public async Task LR10_import_makes_the_order_ResultAvailable_and_removes_it_from_lab_due_and_an_order_with_results_cannot_be_cancelled()
    {
        var c = await LrSetupAsync();
        // 次回の受診で当たる指示（診療日を過去にずらした別の受付）：結果が付く前は「本日の検査あり」に数える
        Assert.Equal("Ordered", await ProgressOfAsync(c.S.Physician, c.E1, c.O1));
        var dueBefore = await LabDueCountAsync(c.S.Clerk, c.E1);
        await ImportOkAsync(c.S.Clerk, File([R("R-1", c.O1, c.N1, c.Today)]));
        Assert.Equal("ResultAvailable", await ProgressOfAsync(c.S.Physician, c.E1, c.O1), ignoreCase: true);
        Assert.True(await LabDueCountAsync(c.S.Clerk, c.E1) <= dueBefore);
        var cancel = await CancelLabAsync(c.S.Physician, c.O1, c.P1, c.E1, c.V1);
        await AssertProblemAsync(cancel, HttpStatusCode.Conflict, "lab-order-has-results");
        Assert.Equal(0, await CountLabCancellationsAsync(c.S.Tenant));
        // 結び付けを取り消せば Ordered に戻り、指示の取消ができる
        var reportId = await ReportIdAsync(c, "R-1");
        AssertSuccess(await UnlinkAsync(c.S.Clerk, reportId, 1, c.P1));
        Assert.Equal("Ordered", await ProgressOfAsync(c.S.Physician, c.E1, c.O1), ignoreCase: true);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, c.O1, c.P1, c.E1, c.V1)).StatusCode);
    }

    // ---------- LR-14（HTTP から見える範囲：取り込む日の境界） ----------

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public async Task LR14_report_date_equal_to_the_import_day_in_Japan_passes_and_the_day_after_is_field_invalid_and_birth_date_has_the_same_boundary()
    {
        var c = await LrSetupAsync();
        var today = c.Today; // DB の now() の日本の日付。UTC の日付ではない（日本時間の 0〜9 時でも通る）
        Assert.Equal(HttpStatusCode.Created, (await ImportAsync(c.S.Clerk, File([R("N-1", "", "", today, reported: today, collected: today)]))).Status);
        var tomorrow = Iso(today, 1);
        var future = await ImportAsync(c.S.Clerk, File([R("N-2", "", "", today, reported: tomorrow, collected: today)]));
        Assert.Equal("field-invalid", CodeOf(future));
        Assert.Equal("reportDate", (string?)future.Body!["field"]);
        Assert.Equal(HttpStatusCode.Created, (await ImportAsync(c.S.Clerk, File([R("N-3", "", "", today, birth: today, collected: today, reported: today)]))).Status);
        var futureBirth = await ImportAsync(c.S.Clerk, File([R("N-4", "", "", today, birth: tomorrow, collected: tomorrow, reported: today)]));
        Assert.Equal("field-invalid", CodeOf(futureBirth));
        Assert.Equal(2, (await RowsAsync(c.S.Tenant)).Reports);
    }

    [Fact]
    [Trait("Req", "REQ-601-1")]
    public async Task LR14_comma_control_characters_invisible_characters_and_a_value_with_a_trailing_newline_are_field_invalid_and_a_wrong_order_ref_format_is_not_rejected_but_unmatched()
    {
        var c = await LrSetupAsync();
        foreach (var name in new[] { "架空\u0009太郎", "架空\u0001太郎", "架空\u200B太郎", "架空\u2028太郎", "架空\u2029太郎", "架空\u0085太郎", "架空\"太郎" })
        {
            var r = await ImportAsync(c.S.Clerk, File([R("Z-1", "", "", c.Today, name: name)]));
            Assert.Equal("field-invalid", CodeOf(r));
        }

        Assert.Equal("field-count", CodeOf(await ImportAsync(c.S.Clerk, File([R("Z-1", "", "", c.Today, name: "架空,太郎")])))); // 欄の中のコンマは欄の数が合わなくなる
        // 先頭の BOM 1つは読み飛ばす。CRLF と LF が混ざってもよい
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(File([R("Z-2", "", "", c.Today), R("Z-3", "", "", c.Today, item: "FPG")], lineEnd: "\r\n")).ToArray();
        Assert.Equal(HttpStatusCode.Created, (await ImportAsync(c.S.Clerk, withBom)).Status);
        // 指示の識別子の書式違いは拒まず、照合できなかった理由になる
        Assert.Equal(HttpStatusCode.Created, (await ImportAsync(c.S.Clerk, File([R("Z-4", "zzz", c.N1, c.Today)]))).Status);
        Assert.Equal("order-ref-invalid", await ReasonOfAsync(c, "Z-4"));
    }

    // ---------- LR-16 CASE-01 ----------

    [Fact]
    [Trait("Req", "REQ-602-7")]
    public async Task LR16_CASE01_HbA1c_values_of_P1_and_P1prime_can_be_made_and_P1_never_gets_the_P1prime_value()
    {
        var c = await LrSetupAsync();
        string D(int days) => Iso(c.Today, days);
        var file = File([
            R("C01-84", "", c.N1, D(-84), item: "HBA1C", value: "7.5", collected: D(-84), reported: D(-83)),
            R("C01-56", "", c.N1, D(-56), item: "HBA1C", value: "7.6", collected: D(-56), reported: D(-55)),
            R("C01-27", "", c.N1, D(-27), item: "HBA1C", value: "7.4", collected: D(-27), reported: D(-26)),
            R("C02-27", "", c.N2, D(-27), person: 2, item: "HBA1C", value: "8.3", collected: D(-27), reported: D(-26)),
        ]);
        var body = await ImportOkAsync(c.S.Clerk, file);
        Assert.Equal(4, (int)body["unmatchedCount"]!); // 指示の識別子なし：手で結び付ける
        foreach (var (acc, patient, number) in new[] { ("C01-84", c.P1, 1), ("C01-56", c.P1, 1), ("C01-27", c.P1, 1), ("C02-27", c.P2, 2) })
        {
            var response = await LinkNoOrderAsync(c, await ReportIdAsync(c, acc), patient);
            AssertSuccess(response);
        }

        Assert.Equal("7.4,7.5,7.6", await CsvOfAsync(c.P1));
        Assert.Equal("8.3", await CsvOfAsync(c.P2));
        Assert.Equal(c.S.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT reviewer_staff_id FROM orders.lab_result_link WHERE tenant_id = @t AND patient_id = @p LIMIT 1", ("t", c.S.Tenant.Id), ("p", Guid.Parse(c.P1))))!);
    }

    private async Task<string> CsvOfAsync(string patientId) =>
        (string)(await ScalarAdminAsync("""
            SELECT coalesce(string_agg(x.value_text, ',' ORDER BY x.value_text), '')
            FROM orders.lab_result_link l JOIN orders.lab_result x ON x.tenant_id = l.tenant_id AND x.report_id = l.report_id
            WHERE l.patient_id = @p AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, ("p", Guid.Parse(patientId))))!;

    // ---------- LR-17 ----------

    [Fact]
    [Trait("Req", "REQ-602-1")]
    public async Task LR17_unmatched_list_counts_follow_import_manual_link_and_unlink_and_urgent_reports_come_first()
    {
        var c = await LrSetupAsync();
        Assert.Equal(0, (int)(await UnmatchedAsync(c.S.Clerk))["totalCount"]!);
        await ImportOkAsync(c.S.Clerk, File([
            R("L-1", "", c.N1, c.Today, flag: ""),
            R("L-2", "", c.N1, c.Today, flag: "P"),
            R("L-3", "", c.N2, c.Today, person: 2, flag: "H"),
            R("L-4", "", c.N2, c.Today, person: 2, flag: "LL"),
        ]));
        var list = await UnmatchedAsync(c.S.Clerk);
        Assert.Equal(4, (int)list["totalCount"]!);
        Assert.Equal(2, (int)list["urgentCount"]!); // P・HH・LL
        var items = list["items"]!.AsArray();
        Assert.True((bool)items[0]!["hasUrgentFlag"]! && (bool)items[1]!["hasUrgentFlag"]!, "緊急の印のある報告が先に並ばない");
        Assert.False((bool)items[2]!["hasUrgentFlag"]!);
        Assert.Contains(items, i => (bool)i!["hasAbnormalFlag"]!); // H は届いた印のまま
        var reportId = await ReportIdAsync(c, "L-2");
        AssertSuccess(await LinkNoOrderAsync(c, reportId, c.P1));
        var afterLink = await UnmatchedAsync(c.S.Clerk);
        Assert.Equal(3, (int)afterLink["totalCount"]!);
        Assert.Equal(1, (int)afterLink["urgentCount"]!);
        AssertSuccess(await UnlinkAsync(c.S.Clerk, reportId, 1, c.P1));
        var afterUnlink = await UnmatchedAsync(c.S.Clerk);
        Assert.Equal(4, (int)afterUnlink["totalCount"]!);
        Assert.Equal(2, (int)afterUnlink["urgentCount"]!);
        Assert.True(await AuditCountAsync(c.S.Tenant, "lab_reports.unmatched_viewed") >= 3, "一覧の読みの監査（件数だけ）が残らない");
    }
}
