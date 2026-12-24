using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方箋の発行（印刷）の受入試験（#541、リスクA。prescription-slips.md 7.0・7.1・9節、12.1 の PS-01〜PS-09・PS-39）。実装より先に qa が書いた。
/// </summary>
public sealed class Issue541SlipIssueTests : Issue541SlipTestBase
{
    /// <summary>
    /// 医療機関を用意し、別の患者の処方箋を1枚刷っておく。1枚も刷っていない医療機関では、印刷の監査を0件どうしで比べることになり、
    /// 監査の値の書き誤りがあっても通ってしまうため（<see cref="AssertNothingIssuedAsync"/> は1件以上を求める）。
    /// </summary>
    private async Task<World> WorldWithAPrintedSlipAsync()
    {
        var w = await WorldAsync();
        await IssueOkAsync(w, await FinalizedAsync(w, await VisitAsync(w, 3)));
        return w;
    }

    /// <summary>409 で、発行の行も印刷の監査も増えず、拒否の記録が残ることを確かめる。印刷の監査は、発行の行と同じ数（1件以上）あることも見る。</summary>
    private async Task AssertNothingIssuedAsync(World w, Func<Task<HttpResponseMessage>> send, string code, bool denied = true)
    {
        var rows = await SlipRowsAsync(w.Tenant);
        var printed = await CountAuditAsync(w.Tenant, "prescription.printed", null, "succeeded");
        Assert.True(printed >= 1, "印刷の監査が1件もないので、増えていないことを確かめられない");
        Assert.Equal(rows[0], printed); // 発行の行1つに、印刷の監査が1件
        var denials = await DenialsAsync(w.Tenant);
        var response = await send();
        var text = await response.Content.ReadAsStringAsync(Ct);
        await ProblemAsync(response, HttpStatusCode.Conflict, code);
        Assert.DoesNotContain("document", text, StringComparison.Ordinal); // 409 は写しを返さない
        Assert.DoesNotContain(DrugAName, text, StringComparison.Ordinal);
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        Assert.Equal(printed, await CountAuditAsync(w.Tenant, "prescription.printed", null, "succeeded"));
        if (denied) Assert.True(await DenialsAsync(w.Tenant) > denials, $"{code} の拒否の記録が残っていない（9.2）");
    }

    // ======================= PS-01 =======================

    [Fact]
    [Trait("Req", "REQ-511-1")]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-511-3")]
    [Trait("Req", "CASE-01-R10")]
    public async Task PS01_a_clerk_prints_a_finalized_outside_prescription_and_the_issue_row_keeps_staff_time_version_and_the_digest_of_the_stored_text()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);

        var response = await IssueAsync(w.Clerk, r);
        AssertNoStore(response);
        var body = await OkAsync(response, HttpStatusCode.Created);
        Assert.Equal((r.Rx, at.P, at.E), ((string)body["prescriptionId"]!, (string)body["patientId"]!, (string)body["encounterId"]!));
        Assert.Equal(1, (int)body["issueNumber"]!);
        Assert.False(body["usePeriodElapsed"]!.GetValue<bool>());
        Assert.False(body["insuranceOutOfPeriod"]!.GetValue<bool>());

        var slip = (string)body["slipId"]!;
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.prescription_slip
            WHERE id = @i AND tenant_id = @t AND prescription_id = @r AND patient_id = @p AND version_id = @v AND version_number = 1 AND issue_number = 1
              AND prescriber = @doctor AND issued_by = @clerk AND reissue_cause IS NULL AND reissue_reason IS NULL AND prev_issue_number IS NULL
              AND slip_date = (issued_at AT TIME ZONE 'Asia/Tokyo')::date AND issued_at > now() - interval '5 minutes' AND issued_at <= now()
              AND form_edition = '2026-06-01' AND content_schema = 1 AND page_count = 1
            """, ("i", Guid.Parse(slip)), ("t", w.Tenant.Id), ("r", Guid.Parse(r.Rx)), ("p", Guid.Parse(at.P)), ("v", Guid.Parse(r.V)),
            ("doctor", w.S.PhysicianStaff.StaffId), ("clerk", w.S.ClerkStaffId)));

        // 要約値は、DB から読んだ文字列の UTF-8 のバイト列から作った値と同じ（3.3）。DB 側の計算でも同じになる
        var content = (await SlipColumnAsync(slip, "content"))!;
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content))), await SlipColumnAsync(slip, "content_sha256"));

        // 応答の写しは、保存した写しと同じ中身（6.8）
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(content), body["document"]), "応答の写しが、保存した写しと違う");
        Assert.Equal(await SlipColumnAsync(slip, "slip_date"), (string)body["slipDate"]!);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "CASE-01-R10")]
    public async Task PS01_the_document_carries_the_required_items_of_this_patient_prescriber_and_facility()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var issued = await IssueOkAsync(w, await FinalizedAsync(w, at));
        var d = issued.Document;

        Assert.Equal(1, (int)d["schema"]!);
        Assert.Equal("2026-06-01", (string)d["formEdition"]!);
        Assert.Equal($"{issued.Id[..8].ToUpperInvariant()}-1", (string)d["slipLabel"]!);
        Assert.Null(d["reissue"]);
        Assert.Null(d["insurance"]);
        Assert.Equal((string)issued.Body["slipDate"]!, (string)d["slipDate"]!);
        var date = DateOnly.Parse((string)d["slipDate"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($"令和{date.Year - 2018}年{date.Month}月{date.Day}日", (string)d["slipDateText"]!);

        var patient = d["patient"]!;
        Assert.Equal(at.Number, (string)patient["patientNumber"]!);
        Assert.Equal("架空　太郎", (string)patient["name"]!);
        Assert.Equal("昭和55年4月2日（1980年）", (string)patient["birthDateText"]!);
        Assert.Equal($"満{AgeOn(new DateOnly(1980, 4, 2), date)}歳", (string)patient["ageText"]!);
        Assert.Equal("male", (string)patient["sex"]!);
        Assert.Null(patient["relationship"]); // 主保険がなければ区分は null

        var facility = d["facility"]!;
        Assert.Equal((FacilityName, FacilityAddress, "000-0000-0000", "13", "1", "0000000"),
            ((string)facility["name"]!, (string)facility["address"]!, (string)facility["phone"]!, (string)facility["prefectureCode"]!, (string)facility["scoreTableCode"]!, (string)facility["institutionCode"]!));
        Assert.Equal("架空 医師一", (string)d["prescriber"]!["name"]!);
        Assert.Equal(DrugAName, (string)Assert.Single(LinesOf(d))["drugName"]!);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    public async Task PS01_a_name_corrected_after_finalization_is_printed_with_the_current_demographics_version()
    {
        // 6.3：確定の後に氏名が訂正されていれば、訂正した氏名を刷る。発行の行は基本情報の版を残す
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var opened = await OpenAsync(w.Clerk, at.P);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(w.Clerk, at.P, opened, name: "架空　改太郎", reason: "試験用の訂正")).StatusCode);

        var issued = await IssueOkAsync(w, r);
        Assert.Equal("架空　改太郎", (string)issued.Document["patient"]!["name"]!);
        Assert.Equal("2", await SlipColumnAsync(issued.Id, "patient_demographics_version"));
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Req", "REQ-801-1")]
    public async Task PS01_printing_leaves_one_print_audit_on_the_slip_and_a_view_audit_and_no_drug_name_reaches_the_audit_or_the_log()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var prepared = await PreparedBodyAsync(w.Clerk, r); // 窓の中身の読み（8.1）は、発行の閲覧の記録と分けて数える
        var viewed = await CountAuditAsync(w.Tenant, "patient.viewed", at.P);
        var response = await OkAsync(await IssueAsync(w.Clerk, r.Rx, prepared), HttpStatusCode.Created);
        var issued = new Slip((string)response["slipId"]!, (int)response["issueNumber"]!, response);
        Assert.Equal(1, await AuditTargetAsync(w.Tenant, "prescription.printed", "prescription_slip", issued.Id, at.P));
        Assert.Equal(viewed + 1, await CountAuditAsync(w.Tenant, "patient.viewed", at.P)); // 応答が識別情報と処方の中身を返すため（7.1 の10）
        foreach (var fragment in new[] { DrugAName, "毎食後", FacilityName, FacilityAddress })
        {
            Assert.False(await AuditRowsContainAsync(w.Tenant, fragment), $"監査に {fragment} が出ている");
            AssertLogsDoNotContain(fragment);
        }
    }

    // ======================= PS-02・PS-03・PS-04・PS-05 =======================

    [Fact]
    [Trait("Req", "REQ-511-1")]
    [Trait("Req", "REQ-404-4")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS02_a_draft_only_a_cancelled_and_an_inside_prescription_are_not_printed()
    {
        var w = await WorldWithAPrintedSlipAsync();
        var at = await VisitAsync(w);

        // 下書きだけ（確定版がない）：versionId に下書きの処方の ID も、別の知らない ID も入れて試す
        var (draft, revision) = await CreateRxOkAsync(w.Physician, at.E, at.P);
        await SaveRxOkAsync(w.Physician, draft, at.P, at.E, revision, StandardLine(w.M, 1, "1"));
        foreach (var version in new[] { draft, Guid.NewGuid().ToString() })
            await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, new RxOf(at, draft, version)), "version-not-latest");

        var cancelled = await FinalizedAsync(w, at);
        await CancelRxAsync(w, cancelled);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, cancelled), "prescription-cancelled");

        var inside = await FinalizedInsideAsync(w, at);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, inside), "not-outside-dispensing");
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS03_PS05_a_version_replaced_by_a_correction_is_not_printed_and_the_corrected_version_is()
    {
        var w = await WorldWithAPrintedSlipAsync();
        var at = await VisitAsync(w);
        var v1 = await FinalizedAsync(w, at);
        var (v2, _) = await CorrectAsync(w, v1);

        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, v1), "version-not-latest");
        var issued = await IssueOkAsync(w, v2); // 訂正の後の版は刷れる（一度も刷っていなければ第1回で、再発行ではない）
        Assert.Equal(1, issued.IssueNumber);
        Assert.Equal(v2.V, await SlipColumnAsync(issued.Id, "version_id"));
        Assert.Contains("2錠", (string)LinesOf(issued.Document).Single()["directionsText"]!, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS05_the_old_version_id_of_a_cancelled_prescription_is_not_printed_even_after_it_was_printed_once()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var v1 = await FinalizedAsync(w, at);
        await IssueOkAsync(w, v1);
        var (v2, _) = await CorrectAsync(w, v1);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, v1, "print_failed"), "version-not-latest");
        await CancelRxAsync(w, v2);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, v1, "correction"), "prescription-cancelled");
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, v2, "correction"), "prescription-cancelled");
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-560")]
    [Trait("Hazard", "HZ-141")]
    public async Task PS04_a_prescription_with_an_open_correction_is_not_printed_until_it_is_discarded_or_finalized()
    {
        var w = await WorldWithAPrintedSlipAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);

        var first = await StartCorrectingAsync(w, r);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r), "correction-in-progress");
        await DiscardCorrectingAsync(w, r, first);
        await IssueOkAsync(w, r);

        var second = await StartCorrectingAsync(w, r);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r, "damaged"), "correction-in-progress");
        var (next, _) = await FinishCorrectingAsync(w, r, second);
        await IssueOkAsync(w, next, "correction");
    }

    [Fact]
    [Trait("Req", "REQ-511-1")]
    public async Task PS02_a_prescription_whose_reception_was_cancelled_is_not_printed()
    {
        var w = await WorldWithAPrintedSlipAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        // 確定した処方のある受付は取り消しの口で止まりうるので、管理用の接続で受付の状態だけを取消にする（7.1 の手順2 の守りだけを見る）
        await ReplicaAsync(("UPDATE reception.encounter_state SET status = 'cancelled' WHERE tenant_id = @t AND encounter_id = @e", [("t", w.Tenant.Id), ("e", Guid.Parse(at.E))]));
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r), "encounter-cancelled", denied: false);
    }

    // ======================= PS-06・PS-07（取り違え・医療機関の分離） =======================

    [Fact]
    [Trait("Req", "REQ-511-1")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS06_another_patient_with_the_same_kana_or_another_encounter_in_the_body_is_refused_with_a_denial_and_nothing_is_written()
    {
        var w = await WorldWithAPrintedSlipAsync();
        var at1 = await VisitAsync(w, 1);
        var at2 = await VisitAsync(w, 2); // P1'：同じ読み
        var r1 = await FinalizedAsync(w, at1);
        var r2 = await FinalizedAsync(w, at2);
        foreach (var wrong in new[] { at2, at1 with { P = at2.P }, at1 with { E = at2.E } })
        {
            var mismatches = await MismatchDenialsAsync(w.Tenant);
            await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r1 with { At = wrong }), "prescription-context-mismatch");
            Assert.Equal(mismatches + 1, await MismatchDenialsAsync(w.Tenant));
        }

        // 同じ患者・受付でも、別の処方の版を指すと刷れない（P1 の処方に P1' の版）
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r1 with { V = r2.V }), "version-not-latest");
        Assert.Equal((0L, 0L), (await SlipsOfPatientAsync(at1.P), await SlipsOfPatientAsync(at2.P)));

        // 正しい組なら、その患者の分だけが増える
        var issued = await IssueOkAsync(w, r1);
        Assert.Equal(at1.Number, (string)issued.Document["patient"]!["patientNumber"]!);
        Assert.Equal((1L, 0L), (await SlipsOfPatientAsync(at1.P), await SlipsOfPatientAsync(at2.P)));
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Req", "REQ-511-1")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS07_staff_of_another_tenant_get_404_for_printing_reading_handover_settlement_and_waiver_and_nothing_is_written()
    {
        var a = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック");
        var at = await VisitAsync(a);
        var r = await FinalizedAsync(a, at);
        var issued = await IssueOkAsync(a, r);
        var (rowsA, rowsB) = (await SlipRowsAsync(a.Tenant), await SlipRowsAsync(b.Tenant));

        foreach (var response in new[]
                 {
                     await IssueAsync(b.Clerk, r),
                     await IssueAsync(b.Clerk, r, "lost"),
                     await HandOverAsync(b.Clerk, issued.Id, at),
                     await SettleAsync(b.Clerk, issued.Id, at),
                     await WaiveAsync(b.Physician, r),
                     await b.Clerk.GetAsync($"{Slips}/{issued.Id}"),
                     await SlipsOfAsync(b.Clerk, at.E),
                 })
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{response.RequestMessage?.RequestUri?.AbsolutePath}：{(int)response.StatusCode} {text}");
            Assert.DoesNotContain(DrugAName, text, StringComparison.Ordinal);
            Assert.DoesNotContain("太郎", text, StringComparison.Ordinal);
        }

        Assert.Equal(rowsA, await SlipRowsAsync(a.Tenant));
        Assert.Equal(rowsB, await SlipRowsAsync(b.Tenant));
    }

    // ======================= PS-08（二重に送る・送り直し） =======================

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-565")]
    public async Task PS08_resending_the_same_request_returns_the_same_slip_and_writes_one_row()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var requestId = Guid.NewGuid();
        var first = await IssueOkAsync(w, r, requestId: requestId);
        var again = await IssueAsync(w.Clerk, r, requestId: requestId);
        AssertNoStore(again);
        var body = await OkAsync(again, HttpStatusCode.OK);
        Assert.True(JsonNode.DeepEquals(first.Body, body), "送り直しの応答が、最初の応答と違う");
        Assert.Equal(1, (await SlipRowsAsync(w.Tenant))[0]);
        Assert.Equal(1, await AuditTargetAsync(w.Tenant, "prescription.printed", "prescription_slip", first.Id, at.P));

        // 確かめの印（waiverAcknowledged）は送り直しの比べに入らない（7.1 の手順4）
        Assert.Equal(first.Id, (string)(await OkAsync(await IssueAsync(w.Clerk, r, requestId: requestId, waiverAcknowledged: true), HttpStatusCode.OK))["slipId"]!);

        // 別の requestId の2枚目は止まり、前の発行の番号・日時・職員だけが返る
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r), "slip-already-issued");
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS08_the_same_request_id_with_another_prescription_version_cause_or_reason_is_refused()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var other = await FinalizedAsync(w, at);
        var firstRequest = Guid.NewGuid();
        await IssueOkAsync(w, r, requestId: firstRequest);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, other, requestId: firstRequest), "request-id-reused", denied: false);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r with { V = other.V }, requestId: firstRequest), "request-id-reused", denied: false);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r, "lost", requestId: firstRequest), "request-id-reused", denied: false);

        var secondRequest = Guid.NewGuid();
        await IssueOkAsync(w, r, "other", "架空の理由：窓口で濡れた", requestId: secondRequest);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r, "damaged", "架空の理由：窓口で濡れた", secondRequest), "request-id-reused", denied: false);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r, "other", "架空の理由：別の理由", secondRequest), "request-id-reused", denied: false);
        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r, requestId: secondRequest), "request-id-reused", denied: false);
    }

    [Theory]
    [Trait("Req", "REQ-511-4")]
    [InlineData("correction")]
    [InlineData("cancel")]
    [InlineData("settlement")]
    [InlineData("reissue")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS08_resending_after_the_slip_stopped_being_current_does_not_return_the_document(string change)
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var requestId = Guid.NewGuid();
        var issued = await IssueOkAsync(w, r, requestId: requestId);
        switch (change)
        {
            case "correction": await CorrectAsync(w, r); break;
            case "cancel": await CancelRxAsync(w, r); break;
            case "settlement": await OkAsync(await SettleAsync(w.Clerk, issued.Id, at, "retrieved"), HttpStatusCode.OK); break;
            case "reissue": await IssueOkAsync(w, r, "lost"); break;
        }

        await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r, requestId: requestId), "slip-not-current");
    }

    /// <summary>
    /// 発行の応答が届かないまま送り直す間に医師が訂正を始めると、送り直しでも写しを返さない（3.8・7.1 の手順3。PR #1015 の臨床安全の S1・動作確認の M1）。
    /// 第1回の発行と、再発行（区分つき）の送り直しの両方で見る。409 には、発行は済んでいると分かるよう、発行の番号・日時・職員が付く。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-560")]
    [Trait("Hazard", "HZ-141")]
    public async Task PS08_PS04_resending_while_a_correction_is_open_returns_no_document_and_the_same_slip_comes_back_after_it_is_discarded()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        foreach (var (cause, number) in new[] { ((string?)null, 1), ("damaged", 2) })
        {
            var requestId = Guid.NewGuid();
            var issued = await IssueOkAsync(w, r, cause, requestId: requestId);
            Assert.Equal(number, issued.IssueNumber);

            var correcting = await StartCorrectingAsync(w, r);
            await AssertNothingIssuedAsync(w, () => IssueAsync(w.Clerk, r, cause, requestId: requestId), "correction-in-progress");
            var refused = await ProblemAsync(await IssueAsync(w.Clerk, r, cause, requestId: requestId), HttpStatusCode.Conflict, "correction-in-progress");
            Assert.Equal(number, (int?)refused["issueNumber"]);
            Assert.NotNull((string?)refused["issuedAt"]);
            Assert.NotNull((string?)refused["issuedBy"]);
            Assert.NotNull((string?)refused["author"]);

            await DiscardCorrectingAsync(w, r, correcting);
            var again = await OkAsync(await IssueAsync(w.Clerk, r, cause, requestId: requestId), HttpStatusCode.OK);
            Assert.True(JsonNode.DeepEquals(issued.Body, again), "訂正を破棄した後の送り直しの応答が、最初の応答と違う");
            Assert.Equal(number, (await SlipRowsAsync(w.Tenant))[0]);
        }
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-565")]
    public async Task PS08_two_simultaneous_prints_with_different_request_ids_make_one_slip()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var responses = await Task.WhenAll(IssueAsync(w.Clerk, r), IssueAsync(w.Physician, r));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(x => x.StatusCode).Order());
        await ProblemAsync(responses.Single(x => x.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict, "slip-already-issued");
        Assert.Equal(1, (await SlipRowsAsync(w.Tenant))[0]);
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    public async Task PS08_two_simultaneous_sends_of_the_same_request_id_make_one_slip_and_both_name_it()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var requestId = Guid.NewGuid();
        var responses = await Task.WhenAll(IssueAsync(w.Clerk, r, requestId: requestId), IssueAsync(w.Clerk, r, requestId: requestId));
        var ids = new HashSet<string>();
        foreach (var response in responses) ids.Add((string)(await OkAsync(response, HttpStatusCode.Created, HttpStatusCode.OK))["slipId"]!);
        Assert.Single(ids);
        Assert.Equal(1, (await SlipRowsAsync(w.Tenant))[0]);
    }

    // ======================= PS-09（権限） =======================

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-511-1")]
    public async Task PS09_a_dietitian_and_a_nurse_without_the_setting_get_403_everywhere_and_a_nurse_allowed_by_the_setting_can_print()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, 1);
        var other = await VisitAsync(w, 2);
        var r = await FinalizedAsync(w, at);
        var issued = await IssueOkAsync(w, r);
        var dietitian = await LoginAsync(w.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var nurse = await LoginAsync(w.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var rows = await SlipRowsAsync(w.Tenant);
        var mismatches = await MismatchDenialsAsync(w.Tenant);

        foreach (var browser in new[] { dietitian, nurse })
            foreach (var target in new[] { at, other }) // 本文の患者を違えても 403 で、取り違えの未遂の記録は増えない（7.0 の順）
                foreach (var response in new[]
                         {
                             await IssueAsync(browser, r with { At = target }, "lost"),
                             await HandOverAsync(browser, issued.Id, target),
                             await SettleAsync(browser, issued.Id, target),
                             await browser.GetAsync($"{Slips}/{issued.Id}"),
                             await SlipsOfAsync(browser, at.E),
                             await browser.GetAsync(AttentionPath),
                         })
                {
                    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                    Assert.DoesNotContain(DrugAName, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
                }

        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        Assert.Equal(mismatches, await MismatchDenialsAsync(w.Tenant));

        Assert.Equal(HttpStatusCode.OK, (await PutSettingAsync(w.Admin, "staff.prescription_print_roles", NurseOnly)).StatusCode);
        await IssueOkAsync(w, r, "lost", by: nurse);
        await SlipsOfOkAsync(nurse, at.E);
        Assert.Equal(HttpStatusCode.Forbidden, (await IssueAsync(dietitian, r, "lost")).StatusCode); // 栄養士は設定でも広がらない
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task PS09_without_a_login_or_an_antiforgery_token_nothing_is_written()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var issued = await IssueOkAsync(w, r);
        var rows = await SlipRowsAsync(w.Tenant);
        var writes = new (string Path, JsonObject Body)[]
        {
            ($"{Rx}/{r.Rx}/slips", IssueBody(r, cause: "lost")),
            ($"{Slips}/{issued.Id}/handover", SlipActionBody(at)),
            ($"{Slips}/{issued.Id}/settlement", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = at.P, ["encounterId"] = at.E, ["outcome"] = "retrieved" }),
            ($"{Rx}/{r.Rx}/slip-waivers", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = at.P, ["encounterId"] = at.E, ["versionId"] = r.V, ["reason"] = "pharmacy_inquiry" }),
        };
        foreach (var (path, body) in writes)
        {
            Assert.False((await w.Physician.SendAsync(HttpMethod.Post, path, body, withAntiforgery: false)).IsSuccessStatusCode, path);
            Assert.False((await NewBrowser().SendAsync(HttpMethod.Post, path, body, withAntiforgery: false)).IsSuccessStatusCode, path);
        }

        foreach (var path in new[] { $"{Slips}/{issued.Id}", AttentionPath, $"{Enc}/{at.E}/prescription-slips" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync(path)).StatusCode);
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
    }

    // ======================= 入力の誤り =======================

    [Theory]
    [Trait("Req", "REQ-511-1")]
    [InlineData("requestId", "\"not-a-guid\"")]
    [InlineData("requestId", null)]
    [InlineData("patientId", "\"x\"")]
    [InlineData("encounterId", null)]
    [InlineData("versionId", null)]
    [InlineData("versionId", "\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("reissue", "\"lost\"")]
    [InlineData("reissue", "{\"cause\":\"reprint\"}")]
    [InlineData("reissue", "{\"cause\":\"lost\",\"memo\":\"x\"}")]
    [InlineData("reissue", "{\"cause\":\"other\",\"reason\":\"理由\\u202e\"}")]
    [InlineData("waiverAcknowledged", "\"yes\"")]
    [InlineData("slipDate", "\"2026-01-01\"")] // 本文の知らない項目（8.2）。交付年月日は画面から決められない
    public async Task Input_errors_in_the_issue_body_are_400_and_write_nothing(string key, string? json)
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        await IssueOkAsync(w, r);
        var rows = await SlipRowsAsync(w.Tenant);
        var body = IssueBody(r, cause: "lost");
        if (json is null) body.Remove(key); else body[key] = JsonNode.Parse(json);
        var response = await IssueAsync(w.Clerk, r.Rx, body);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{key}={json}：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-511-1")]
    public async Task Unknown_prescriptions_and_slips_are_404()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var unknown = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.NotFound, (await IssueAsync(w.Clerk, r with { Rx = unknown })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await HandOverAsync(w.Clerk, unknown, at)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SettleAsync(w.Clerk, unknown, at)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WaiveAsync(w.Physician, r with { Rx = unknown })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Clerk.GetAsync($"{Slips}/{unknown}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SlipsOfAsync(w.Clerk, unknown)).StatusCode);
    }

    // ======================= PS-39（閲覧の理由）・途中で止まる =======================

    [Fact]
    [Trait("Req", "REQ-801-1")]
    [Trait("Req", "REQ-511-3")]
    public async Task PS39_printing_and_reading_a_prescription_of_a_patient_without_a_visit_today_needs_an_access_reason_when_the_setting_requires_it()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        await AgeAsync(w.Tenant, 1); // 前の日の受付
        await EnableAccessReasonRequiredAsync(w.Tenant);

        var rows = await SlipRowsAsync(w.Tenant);
        await ProblemAsync(await IssueAsync(w.Clerk, r), HttpStatusCode.Forbidden, "access-reason-required");
        await ProblemAsync(await SlipsOfAsync(w.Clerk, at.E), HttpStatusCode.Forbidden, "access-reason-required");
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant)); // 発行の行だけが残らない（9.2）
        Assert.Equal(0, await CountAuditAsync(w.Tenant, "prescription.printed", null, "succeeded"));

        var issued = await OkAsync(await IssueAsync(w.Clerk, r.Rx, IssueBody(r, accessReason: AccessReason)), HttpStatusCode.Created);
        Assert.Equal(1, await CountAuditAsync(w.Tenant, "prescription.printed", null, "succeeded")); // 理由つきで刷れば1件になる（上の0件が、数え方の誤りでないこと）
        await SlipsOfOkAsync(w.Clerk, at.E, AccessReason);
        var slip = (string)issued["slipId"]!;
        await ProblemAsync(await w.Clerk.GetAsync($"{Slips}/{slip}"), HttpStatusCode.Forbidden, "access-reason-required");
        await OkAsync(await w.Clerk.GetAsync($"{Slips}/{slip}?accessReason={AccessReason}"), HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Req", "REQ-801-1")]
    [Trait("Req", "REQ-511-3")]
    public async Task When_the_audit_cannot_be_written_no_slip_handover_settlement_or_waiver_remains()
    {
        // 途中で止まる：監査の連鎖の錠が取れない間は、発行・交付・始末・出さないの記録の行だけが残らない（1つの作業の単位。7節の冒頭）
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var issued = await IssueOkAsync(w, await FinalizedAsync(w, at));
        var corrected = await FinalizedAsync(w, await VisitAsync(w, 2)); // 受付の錠で待たせ合わないよう、別々の受付にする
        await IssueOkAsync(w, corrected);
        (corrected, _) = await CorrectAsync(w, corrected);
        var fresh = await FinalizedAsync(w, await VisitAsync(w, 3));
        var old = await FinalizedAsync(w, await VisitAsync(w, 4)); // 取消で古くなった紙。始末だけが残ると、薬局に連絡しないまま知らせが消える
        var oldSlip = await IssueOkAsync(w, old);
        await CancelRxAsync(w, old);
        var rows = await SlipRowsAsync(w.Tenant);
        var prepared = await PreparedBodyAsync(w.Clerk, fresh); // 窓の中身の読み（8.1）も閲覧の記録を書くので、錠を取る前に済ませる
        await using (await HoldAuditLockAsync(w.Tenant))
        {
            var responses = await Task.WhenAll(IssueAsync(w.Clerk, fresh.Rx, prepared), HandOverAsync(w.Clerk, issued.Id, at), WaiveAsync(w.Physician, corrected),
                SettleAsync(w.Clerk, oldSlip.Id, old.At));
            Assert.All(responses, x => Assert.Equal(HttpStatusCode.ServiceUnavailable, x.StatusCode));
        }

        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        Assert.Equal((true, true), await ListMarksAsync(w, old.At.E)); // 失敗した始末では、知らせが消えない
        Assert.Equal(0, await AuditTargetAsync(w.Tenant, "prescription.slip_settled", "prescription_slip", oldSlip.Id, old.At.P));

        await IssueOkAsync(w, fresh); // 錠が外れれば刷れる
        await OkAsync(await SettleAsync(w.Clerk, oldSlip.Id, old.At), HttpStatusCode.OK); // 始末も記録できる
        Assert.Equal((false, false), await ListMarksAsync(w, old.At.E));
    }
}
