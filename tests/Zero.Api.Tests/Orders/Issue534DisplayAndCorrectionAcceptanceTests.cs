using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査結果の表示（REQ-603 の1〜6、REQ-302、CASE-01-S3）と訂正の受け方・取り込めていない訂正の印（#534、リスクA）。
/// 系列は単位で分ける／基準範囲との比べは検査会社の範囲だけ・検査会社の印と別の項目／目標値・換算値を出さない／値は届いた文字のまま／
/// 識別の欄が変わる・項目が欠ける・報告日が戻る訂正はファイルごと拒み、拒んだ訂正の印と知らせを出す（HZ-522）／時系列の読み手。
/// 設計メモ 10.1 の LV-1・LV-2・LV-3・LV-6・LV-13・LV-17・LV-18・LV-20。実装より先に qa が書いた（実装前の受入テスト）。
/// </summary>
public sealed partial class Issue534DisplayAndCorrectionAcceptanceTests : Issue534LabReviewTestBase
{
    // ---------- LV-1 ----------

    [Fact]
    [Trait("Req", "REQ-603-1")]
    public async Task LV1_series_are_keyed_by_source_item_code_and_unit_so_percent_and_mmol_per_mol_and_empty_unit_never_share_a_column()
    {
        var v = await LvSetupAsync();
        var y = Yesterday(v.C);
        await ImportOkAsync(v.S.Clerk, Batch(
            R("V1-A", v.C.O1, v.C.N1, v.C.Today, item: "HBA1C", itemName: "HbA1c", value: "7.4", unit: "%"),
            R("V1-B", "", "", y, item: "HBA1C", itemName: "HbA1c(IFCC)", value: "57", unit: "mmol/mol", low: "", high: "", collected: y, reported: y),
            R("V1-C", "", "", y, item: "HBA1C", itemName: "HbA1c", value: "7.5", unit: "", low: "", high: "", collected: y, reported: y)));
        foreach (var acc in new[] { "V1-B", "V1-C" }) AssertSuccess(await LinkNoOrderAsync(v.C, await ReportIdAsync(v.C, acc), v.C.P1));

        var series = Items(await LabResultsOkAsync(v.DoctorA, v.C.P1), "series").Where(s => (string)s["itemCode"]! == "HBA1C").ToArray();
        Assert.Equal(3, series.Length);
        Assert.Equal(["", "%", "mmol/mol"], series.Select(s => (string)s["unit"]!).Order(StringComparer.Ordinal).ToArray());
        foreach (var s in series)
        {
            Assert.All(Items(s, "points"), p => Assert.Single(series, x => Items(x, "points").Any(q => (string)q["resultId"]! == (string)p["resultId"]!)));
            Assert.NotEmpty(Items(s, "otherUnitSeries")); // 同じ検査会社・同じ符号で単位の違う系列あり
        }
    }

    // ---------- LV-2・LV-20 ----------

    [Fact]
    [Trait("Req", "REQ-603-3")]
    [Trait("Req", "REQ-603-6")]
    [Trait("Hazard", "HZ-529")]
    public async Task LV2_reference_comparison_uses_only_the_lab_range_with_inclusive_bounds_and_the_lab_flag_is_returned_unchanged_even_when_they_disagree()
    {
        var v = await LvSetupAsync();
        await ImportOkAsync(v.S.Clerk, Batch(
            R("V2-1", v.C.O1, v.C.N1, v.C.Today, item: "LOWEQ", itemName: "下限と同じ", value: "4.6", low: "4.6", high: "6.2", flag: ""),
            R("V2-1", v.C.O1, v.C.N1, v.C.Today, item: "HIGHEQ", itemName: "上限と同じ", value: "6.20", low: "4.6", high: "6.2", flag: "H"), // 印 H と比べ within が食い違う
            R("V2-1", v.C.O1, v.C.N1, v.C.Today, item: "BELOW", itemName: "下限の少し下", value: "4.599999", low: "4.6", high: "6.2", flag: ""),
            R("V2-1", v.C.O1, v.C.N1, v.C.Today, item: "ABOVE", itemName: "上限の上", value: "7.40", low: "4.6", high: "6.2", flag: ""),
            R("V2-1", v.C.O1, v.C.N1, v.C.Today, item: "HONLY", itemName: "上限だけ", value: "-0.5", low: "", high: "6.2", flag: ""),
            R("V2-1", v.C.O1, v.C.N1, v.C.Today, item: "NONE", itemName: "範囲なし", value: "0.123456", low: "", high: "", flag: ""),
            R("V2-1", v.C.O1, v.C.N1, v.C.Today, item: "TEXT", itemName: "文字の値", kind: "T", value: "<0.5", unit: "", low: "", high: "", refText: "(-)", flag: "")));
        var reportId = await ReportIdAsync(v.C, "V2-1");
        var points = PointsOf(await LabResultsOkAsync(v.DoctorA, v.C.P1)).Where(p => (string)p["reportId"]! == reportId).ToArray();
        JsonNode P(string text) => points.Single(p => (string)p["valueText"]! == text);
        Assert.Equal("within", (string)P("4.6")["referenceComparison"]!);
        Assert.Equal("within", (string)P("6.20")["referenceComparison"]!);
        Assert.Equal("H", (string)P("6.20")["labFlag"]!);
        Assert.Equal("below", (string)P("4.599999")["referenceComparison"]!);
        Assert.Equal("above", (string)P("7.40")["referenceComparison"]!);
        Assert.Equal("within", (string)P("-0.5")["referenceComparison"]!);
        Assert.Equal("not-compared", (string)P("0.123456")["referenceComparison"]!);
        Assert.Equal("not-compared", (string)P("<0.5")["referenceComparison"]!);
        // LV-20：値は届いた文字のまま（7.40 を 7.4 にしない）、数は比べにだけ使う
        Assert.Equal(7.4m, (decimal)P("7.40")["valueNumeric"]!);
        var raw = await (await LabResultsAsync(v.DoctorA, v.C.P1)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"7.40\"", raw);
        Assert.Contains("\"6.20\"", raw);
        var detail = await (await DetailAsync(v.DoctorA, reportId)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"7.40\"", detail);
        Assert.Contains("\"<0.5\"", detail.Replace("\\u003C", "<", StringComparison.Ordinal));
        Assert.True((bool)ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), reportId)!["hasOutOfReference"]!);
    }

    // ---------- LV-3 ----------

    [GeneratedRegex("target|goal|egfr|average|mean|trend|delta|slope|converted|estimated|previousvalue|change", RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenKey();

    private static IEnumerable<string> Keys(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(kv => new[] { kv.Key }.Concat(Keys(kv.Value))),
        JsonArray a => a.SelectMany(Keys),
        _ => [],
    };

    [Fact]
    [Trait("Req", "CASE-01-S3")]
    [Trait("Status", "Pending")] // 設定 orders.lab_review.highlight_after_days の置き場（設定の一覧への載せ方）が決まっていない（#534 の【相談】architect）
    [Trait("Req", "REQ-603-4")]
    public async Task LV3_responses_have_no_target_value_converted_value_or_difference_fields_and_no_setting_compares_lab_values_with_a_threshold()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V3-1");
        var bodies = new[]
        {
            await LabResultsOkAsync(v.DoctorA, v.C.P1),
            await DetailOkAsync(v.DoctorA, reportId),
            await PendingOkAsync(v.DoctorA, "mine"),
            await PendingOkAsync(v.DoctorA, "all"),
        };
        foreach (var body in bodies)
        {
            var bad = Keys(body).Where(k => ForbiddenKey().IsMatch(k)).Distinct(StringComparer.Ordinal).ToArray();
            Assert.True(bad.Length == 0, $"目標値・換算値・差の項目がある：{string.Join("・", bad)}");
        }

        // 設定の定義で、検査に関わるキーは目立たせる日数だけ（閾値・目標値の設定を作らない）
        var settings = await (await v.Admin.GetAsync("/api/settings")).Content.ReadAsStringAsync(Ct);
        var labKeys = Regex.Matches(settings, @"orders\.lab[a-z_\.]*").Select(m => m.Value).Distinct(StringComparer.Ordinal).ToArray();
        Assert.Equal([HighlightKey], labKeys);
        AssertStatusIn(await v.Admin.SendAsync(HttpMethod.Put, Authorization.AuthzApi.Setting("orders.lab_review.target_hba1c"), new { value = 7.0, useDefault = false, expectedRevision = 0, reason = "試験のため" }),
            HttpStatusCode.NotFound, HttpStatusCode.BadRequest);
        // P1 の HbA1c 7.40 % の比べは、検査会社の範囲（上限 6.2）との比べのまま
        var point = PointsOf(await LabResultsOkAsync(v.DoctorA, v.C.P1)).Single(p => (string)p["reportId"]! == reportId && (string)p["valueText"]! == "7.40");
        Assert.Equal("above", (string)point["referenceComparison"]!);
    }

    // ---------- LV-6 ----------

    public static TheoryData<string> IdentityFields => new() { "orderRef", "patientNumber", "name", "kana", "birthDate", "sex", "collectedOn" };

    [Theory]
    [Trait("Req", "REQ-603-5")]
    [Trait("Hazard", "HZ-522")]
    [Trait("Hazard", "HZ-001")]
    [MemberData(nameof(IdentityFields))]
    public async Task LV6_a_correction_whose_identity_field_changed_rejects_the_whole_file_with_report_identity_changed_and_records_the_blocked_report(string field)
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V6-ID");
        var y = Yesterday(v.C);
        var otherOrderRef = Guid.NewGuid().ToString(); // 報告の行すべてで同じ別の指示（行ごとに違えると、報告の中の食い違い report-inconsistent になる）
        string[] Changed(string hba1c) => field switch
        {
            "orderRef" => TwoItems(v.C, "V6-ID", hba1c: hba1c).Select(r => r.Replace(v.C.O1, otherOrderRef, StringComparison.Ordinal)).ToArray(),
            "patientNumber" => TwoItems(v.C, "V6-ID", hba1c: hba1c, number: v.C.N2),
            "name" => TwoItems(v.C, "V6-ID", hba1c: hba1c).Select(r => r.Replace("架空　太郎", "架空　次郎", StringComparison.Ordinal)).ToArray(),
            "kana" => TwoItems(v.C, "V6-ID", hba1c: hba1c).Select(r => r.Replace("カクウ　タロウ", "カクウ　ジロウ", StringComparison.Ordinal)).ToArray(),
            "birthDate" => TwoItems(v.C, "V6-ID", hba1c: hba1c, person: 1).Select(r => r.Replace("1980-04-02", "1980-04-09", StringComparison.Ordinal)).ToArray(),
            "sex" => TwoItems(v.C, "V6-ID", hba1c: hba1c).Select(r => r.Replace(",M,", ",F,", StringComparison.Ordinal)).ToArray(),
            _ => TwoItems(v.C, "V6-ID", hba1c: hba1c, collected: y),
        };
        var before = await RowsAsync(v.S.Tenant);
        var review = await ReviewRowsAsync(v.S.Tenant);
        // 同じファイルに、新しい報告（P1'）も入れる：全部か無しかで入らない
        var file = Batch(Changed("9.90").Concat(TwoItems(v.C, "V6-NEW", person: 2)).ToArray());
        var rejected = await ImportAsync(v.S.Clerk, file);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.Status);
        Assert.Equal("report-identity-changed", CodeOf(rejected));
        Assert.DoesNotContain("9.90", rejected.Body!.ToJsonString()); // 値は返さない
        Assert.Equal(before, await RowsAsync(v.S.Tenant));
        Assert.Equal(review.Corrections, (await ReviewRowsAsync(v.S.Tenant)).Corrections);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_import_rejection_report WHERE report_id = @r AND reason = 'identity-changed'", ("r", Guid.Parse(reportId))));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_report WHERE tenant_id = @t AND accession_no = 'V6-NEW'", ("t", v.S.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-603-5")]
    [Trait("Hazard", "HZ-522")]
    public async Task LV6_a_correction_missing_an_item_is_report_item_missing_a_regressed_report_date_is_report_date_regressed_and_resending_an_older_revision_does_not_roll_back()
    {
        var v = await LvSetupAsync();
        var reportId = await ManualLinkedReportAsync(v, "V6-RULES");
        var y = Yesterday(v.C);
        // 項目が欠けた訂正
        var missing = await ImportAsync(v.S.Clerk, Batch(TwoItems(v.C, "V6-RULES", collected: y, reported: y, hba1c: "8.00", viaOrder: false).Take(1).ToArray()));
        Assert.Equal("report-item-missing", CodeOf(missing));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_import_rejection_report WHERE report_id = @r AND reason = 'item-missing'", ("r", Guid.Parse(reportId))));

        // 改訂2（報告日を今日に）を入れた後、報告日が昨日の訂正は戻り
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V6-RULES", collected: y, reported: v.C.Today, hba1c: "8.10", viaOrder: false)));
        var regressed = await ImportAsync(v.S.Clerk, Batch(TwoItems(v.C, "V6-RULES", collected: y, reported: y, hba1c: "8.20", viaOrder: false)));
        Assert.Equal("report-date-regressed", CodeOf(regressed));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_import_rejection_report WHERE report_id = @r AND reason = 'date-regressed'", ("r", Guid.Parse(reportId))));

        // 改訂1と同じ中身の送り直しは「既に取り込み済みの報告」で、今の値は 8.10 のまま
        var resend = await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V6-RULES", collected: y, reported: y, viaOrder: false)));
        Assert.Equal(1, (int)resend["duplicateReportCount"]!);
        Assert.Equal(0, (int)resend["correctedReportCount"]!);
        var hba1c = PointsOf(await LabResultsOkAsync(v.DoctorA, v.C.P1)).Where(p => (string)p["reportId"]! == reportId && (string)p["valueText"]! is "7.40" or "8.10").Select(p => (string)p["valueText"]!).ToArray();
        Assert.Equal(["8.10"], hba1c);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_report_correction WHERE report_id = @r", ("r", Guid.Parse(reportId))));
    }

    // ---------- LV-18 ----------

    [Fact]
    [Trait("Req", "REQ-603-5")]
    [Trait("Hazard", "HZ-522")]
    public async Task LV18_a_blocked_correction_marks_a_reviewed_report_everywhere_keeps_its_values_and_state_notifies_the_reviewer_until_acked_and_the_mark_survives_the_ack()
    {
        var v = await LvSetupAsync();
        var reportId = await LinkedReportAsync(v, "V18-1");
        var sibling = await LinkedReportAsync(v, "V18-SIB");
        await ReviewCurrentOkAsync(v.DoctorA, reportId, v.C.P1);
        var fingerprint = await ResultsFingerprintAsync(reportId);

        // 患者番号を変えた訂正と、同じファイルの別の報告の受けられる訂正 → ファイルごと拒まれ、別の報告は blocked-by-other
        var rejected = await ImportAsync(v.S.Clerk, Batch(TwoItems(v.C, "V18-1", number: v.C.N2).Concat(TwoItems(v.C, "V18-SIB", fpg: "160")).ToArray()));
        Assert.Equal("report-identity-changed", CodeOf(rejected));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_import_rejection_report WHERE report_id = @r AND reason = 'blocked-by-other'", ("r", Guid.Parse(sibling))));

        // 値は前のまま、確認済みのまま、印は 7.1 の報告と点・7.2・時系列・scope=all に出る
        Assert.Equal(fingerprint, await ResultsFingerprintAsync(reportId));
        var table = await LabResultsOkAsync(v.DoctorA, v.C.P1);
        var report = ReportOf(table, reportId)!;
        Assert.Equal(Reviewed, (string)report["reviewState"]!);
        Assert.NotNull(report["blockedCorrection"]);
        Assert.All(PointsOf(table).Where(p => (string)p["reportId"]! == reportId), p => Assert.NotNull(p["blockedCorrection"]));
        Assert.NotNull(ReportOf(table, sibling)!["blockedCorrection"]);
        var detail = await DetailOkAsync(v.DoctorA, reportId);
        var blocked = Assert.Single(Items(detail, "blockedCorrections"));
        Assert.Equal("identity-changed", (string)blocked["reason"]!);
        Assert.Contains(reportId, await (await HistoryRawAsync(v.DoctorA, v.C.P1)).Content.ReadAsStringAsync(Ct));
        var allRow = Assert.Single(Items(await PendingOkAsync(v.DoctorB, "all")), i => (string)i["reportId"]! == reportId); // 確認済みでも出る
        Assert.Equal(Reviewed, (string)allRow["reviewState"]!);
        Assert.NotNull(allRow["blockedCorrection"]);
        Assert.DoesNotContain(reportId, await PendingReportIdsAsync(v.DoctorA)); // mine の未確認には戻さない

        // 医師Aに知らせ（rejectionId つき）。既読で知らせが消え、印は残る
        var notice = Assert.Single(Items(await PendingOkAsync(v.DoctorA), "blockedCorrectionNotices"), n => (string)n["reportId"]! == reportId);
        Assert.Equal(v.C.P1, (string)notice["patientId"]!);
        var rejectionId = (string)notice["rejectionId"]!;
        await AssertProblemAsync(await BlockedAckAsync(v.DoctorA, reportId, rejectionId, v.C.P2), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        await AssertProblemAsync(await BlockedAckAsync(v.DoctorB, reportId, rejectionId, v.C.P1), HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(HttpStatusCode.NotFound, (await BlockedAckAsync(v.DoctorA, reportId, Guid.NewGuid().ToString(), v.C.P1)).StatusCode);
        Assert.Equal(0, (await ReviewRowsAsync(v.S.Tenant)).BlockedAcks);
        var ack = Guid.NewGuid();
        AssertSuccess(await BlockedAckAsync(v.DoctorA, reportId, rejectionId, v.C.P1, ack));
        Assert.Equal(HttpStatusCode.OK, (await BlockedAckAsync(v.DoctorA, reportId, rejectionId, v.C.P1, ack)).StatusCode);
        Assert.Equal(1, (await ReviewRowsAsync(v.S.Tenant)).BlockedAcks);
        // 既読の成功は1件。上の患者違いの 409 は、同じ操作の denied として別に1件残る（設計 7.x の監査の表「拒否の記録（denied）：操作、職員、対象の ID」）
        const string AckAuditSql = "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'lab_report.blocked_correction_acked' AND outcome = @o";
        Assert.Equal(1, await CountAsync(AckAuditSql, ("t", v.S.Tenant.Id), ("o", "succeeded")));
        Assert.Equal(1, await CountAsync(AckAuditSql, ("t", v.S.Tenant.Id), ("o", "denied")));
        // 別の requestId で同じ知らせを既読にし直しても 200 で二重に書かない。同じ requestId を別の報告の知らせに使うと 409（6.10 の4。PR #854 の推奨）
        Assert.Equal(HttpStatusCode.OK, (await BlockedAckAsync(v.DoctorA, reportId, rejectionId, v.C.P1)).StatusCode);
        var siblingNotice = Assert.Single(Items(await PendingOkAsync(v.DoctorA), "blockedCorrectionNotices"), n => (string)n["reportId"]! == sibling);
        await AssertProblemAsync(await BlockedAckAsync(v.DoctorA, sibling, (string)siblingNotice["rejectionId"]!, v.C.P1, ack), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, (await ReviewRowsAsync(v.S.Tenant)).BlockedAcks);
        Assert.DoesNotContain(Items(await PendingOkAsync(v.DoctorA), "blockedCorrectionNotices"), n => (string)n["reportId"]! == reportId);
        Assert.NotNull(ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), reportId)!["blockedCorrection"]);
        Assert.NotNull(blocked);

        // 同じ中身の拒否がもう一度届いても医師Aにはもう出ない。中身の違う拒否は出る
        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(v.S.Clerk, Batch(TwoItems(v.C, "V18-1", number: v.C.N2)))));
        Assert.DoesNotContain(Items(await PendingOkAsync(v.DoctorA), "blockedCorrectionNotices"), n => (string)n["reportId"]! == reportId);
        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(v.S.Clerk, Batch(TwoItems(v.C, "V18-1", number: v.C.N2, hba1c: "9.10")))));
        Assert.Single(Items(await PendingOkAsync(v.DoctorA), "blockedCorrectionNotices"), n => (string)n["reportId"]! == reportId);

        // 受けられる訂正（識別は同じ）が入ると印が消え、訂正で未確認（訂正あり）に戻る
        await ImportOkAsync(v.S.Clerk, Batch(TwoItems(v.C, "V18-1", hba1c: "7.70")));
        var after = ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), reportId)!;
        Assert.Null(after["blockedCorrection"]);
        Assert.Equal(PendingCorrected, (string)after["reviewState"]!);
    }

    [Fact]
    [Trait("Req", "REQ-604-7")]
    [Trait("Hazard", "HZ-522")]
    public async Task LV18_after_unlinking_a_blocked_report_and_relinking_it_to_another_patient_the_mark_and_a_notice_follow_the_new_link()
    {
        var v = await LvSetupAsync();
        var reportId = await ManualLinkedReportAsync(v, "V18-RELINK");
        var y = Yesterday(v.C);
        Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(v.S.Clerk, Batch(TwoItems(v.C, "V18-RELINK", collected: y, reported: y, viaOrder: false, number: v.C.N2)))));
        AssertSuccess(await UnlinkAsync(v.S.Clerk, reportId, 1, v.C.P1));
        // 照合できなかった一覧に印が出る
        var unmatched = Items(await UnmatchedAsync(v.S.Clerk)).Single(i => (string)i["reportId"]! == reportId);
        Assert.NotNull(unmatched["blockedCorrection"]);
        Assert.Null(ReportOf(await LabResultsOkAsync(v.DoctorA, v.C.P1), reportId));
        // 別の患者に、確認する医師を医師Bとして結び付け直す（画面の文は結び付け直さないよう促すが、API は止めない）
        AssertSuccess(await LinkAsync(v.S.Clerk, reportId, v.C.P2, await DemographicsVersionOfAsync(v.S.Clerk, v.C.P2), 2, null, v.DoctorBStaff.StaffId, reason: "検査会社に確かめた"));
        Assert.NotNull(ReportOf(await LabResultsOkAsync(v.DoctorB, v.C.P2), reportId)!["blockedCorrection"]);
        var row = Assert.Single(Items(await PendingOkAsync(v.DoctorB)), i => (string)i["reportId"]! == reportId);
        Assert.NotNull(row["blockedCorrection"]);
        var notice = Assert.Single(Items(await PendingOkAsync(v.DoctorB), "blockedCorrectionNotices"), n => (string)n["reportId"]! == reportId);
        Assert.Equal(v.C.P2, (string)notice["patientId"]!);
    }

    // ---------- LV-13 ----------

    [Fact]
    [Trait("Req", "REQ-302")]
    public async Task LV13_the_record_history_lists_live_linked_reports_for_physician_nurse_and_dietitian_but_not_for_the_clerk_and_never_unlinked_ones()
    {
        var v = await LvSetupAsync();
        var live = await LinkedReportAsync(v, "V13-LIVE");
        var gone = await ManualLinkedReportAsync(v, "V13-GONE");
        AssertSuccess(await UnlinkAsync(v.S.Clerk, gone, 1, v.C.P1));
        foreach (var reader in new[] { v.DoctorA, v.Nurse, v.Dietitian })
        {
            var raw = await (await HistoryRawAsync(reader, v.C.P1, "?includeVoided=true")).Content.ReadAsStringAsync(Ct);
            Assert.Contains(live, raw);
            Assert.DoesNotContain(gone, raw);
            Assert.DoesNotContain("\"7.40\"", raw); // 値そのものは時系列に出さない
        }

        var clerk = await HistoryRawAsync(v.S.Clerk, v.C.P1);
        if (clerk.StatusCode == HttpStatusCode.OK) Assert.DoesNotContain(live, await clerk.Content.ReadAsStringAsync(Ct));
        // 看護師・管理栄養士は 7.1 を読める。医事職員は読めない
        Assert.Equal(HttpStatusCode.OK, (await LabResultsAsync(v.Nurse, v.C.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LabResultsAsync(v.Dietitian, v.C.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await LabResultsAsync(v.S.Clerk, v.C.P1)).StatusCode);
        Assert.True(await CountAuditAsync(v.S.Tenant, "patient.viewed", v.C.P1) >= 1);
    }

    // ---------- LV-17 ----------

    private static readonly int[] DaysAgo = [84, 56, 27]; // CASE-01 の D-84・D-56・D-27

    [Fact]
    [Trait("Req", "REQ-302")]
    [Trait("Req", "CASE-01-R4")]
    public async Task LV17_case01_scene4_P1_sees_three_hba1c_values_in_one_series_without_P1primes_value_and_reviewing_records_doctor_A_and_the_time()
    {
        var v = await LvSetupAsync();
        var dates = DaysAgo.Select(d => DateOnly.ParseExact(v.C.Today, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).AddDays(-d).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var values = new[] { "7.5", "7.6", "7.4" };
        for (var i = 0; i < 3; i++)
        {
            await ImportOkAsync(v.S.Clerk, Batch(R($"C1-{i}", "", "", dates[i], value: values[i], collected: dates[i], reported: dates[i])));
            AssertSuccess(await LinkNoOrderAsync(v.C, await ReportIdAsync(v.C, $"C1-{i}"), v.C.P1));
        }

        await ImportOkAsync(v.S.Clerk, Batch(R("C1-P2", v.C.O2, v.C.N2, v.C.Today, person: 2, value: "8.3")));
        var series = Assert.Single(Items(await LabResultsOkAsync(v.DoctorA, v.C.P1), "series"), s => (string)s["itemCode"]! == "HBA1C" && (string)s["unit"]! == "%");
        Assert.Equal(values.Reverse().ToArray(), Items(series, "points").Select(p => (string)p["valueText"]!).ToArray()); // 採取日の新しい順
        Assert.DoesNotContain("\"8.3\"", await (await LabResultsAsync(v.DoctorA, v.C.P1)).Content.ReadAsStringAsync(Ct));

        var d27 = await ReportIdAsync(v.C, "C1-2");
        await ReviewCurrentOkAsync(v.DoctorA, d27, v.C.P1);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_review WHERE report_id = @r AND reviewed_by = @by AND reviewed_at IS NOT NULL",
            ("r", Guid.Parse(d27)), ("by", v.DoctorAId)));
    }
}
