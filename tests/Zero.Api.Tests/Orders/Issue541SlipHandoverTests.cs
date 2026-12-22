using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 交付・始末の記録、紙の状態、受付一覧の知らせの受入試験（#541、リスクA。prescription-slips.md 4.3・7.3・7.4・7.5・8.1、12.1 の PS-20〜PS-22・PS-30・PS-31・PS-34〜PS-36）。
/// 実装より先に qa が書いた。DB の側（PS-32）は <c>Issue541SlipDatabaseTests</c>、日をまたぐ一覧（PS-33）と出さないの記録（PS-37・PS-46）は <c>Issue541SlipAttentionTests</c>・<c>Issue541SlipWaiverTests</c>。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue541SlipHandoverTests : Issue541SlipTestBase
{
    private const string Settled = "settled";
    private const string Outdated = "outdated";
    private const string Replaced = "replaced";
    private const string Current = "current";

    /// <summary>409 で、行が増えず、拒否の記録が残ることを確かめる。本文を返す。</summary>
    private async Task<JsonNode> AssertRefusedAsync(World w, Func<Task<HttpResponseMessage>> send, string code, bool denied = true)
    {
        var rows = await SlipRowsAsync(w.Tenant);
        var denials = await DenialsAsync(w.Tenant);
        var json = await ProblemAsync(await send(), HttpStatusCode.Conflict, code);
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        if (denied) Assert.True(await DenialsAsync(w.Tenant) > denials, $"{code} の拒否の記録が残っていない（9.2）");
        return json;
    }

    private async Task<(World W, RxOf R, Slip Slip)> PrintedAsync()
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        return (w, r, await IssueOkAsync(w, r));
    }

    // ======================= PS-20 =======================

    [Fact]
    [Trait("Req", "REQ-511-5")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS20_handing_over_the_current_slip_keeps_who_and_when_resending_is_200_and_a_second_handover_is_409()
    {
        var (w, r, slip) = await PrintedAsync();
        var requestId = Guid.NewGuid();
        var response = await HandOverAsync(w.Clerk, slip.Id, r.At, requestId);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var body = await OkAsync(response, HttpStatusCode.OK);
        Assert.Equal(slip.Id, (string)body["slipId"]!);
        Assert.NotNull(body["handedAt"]);
        Assert.DoesNotContain("太郎", text, StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.prescription_slip_handover
            WHERE slip_id = @i AND tenant_id = @t AND patient_id = @p AND handed_by = @by AND handed_at > now() - interval '5 minutes' AND handed_at <= now()
            """, ("i", Guid.Parse(slip.Id)), ("t", w.Tenant.Id), ("p", Guid.Parse(r.At.P)), ("by", w.S.ClerkStaffId)));
        Assert.Equal(1, await AuditTargetAsync(w.Tenant, "prescription.slip_handed_over", "prescription_slip", slip.Id, r.At.P));

        var again = await OkAsync(await HandOverAsync(w.Clerk, slip.Id, r.At, requestId), HttpStatusCode.OK);
        Assert.True(JsonNode.DeepEquals(body, again));
        await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, slip.Id, r.At), "slip-already-handed-over", denied: false);
        await AssertRefusedAsync(w, () => HandOverAsync(w.Physician, slip.Id, r.At), "slip-already-handed-over", denied: false); // 別の職員でも2度目は止まる
        Assert.Equal(1, await AuditTargetAsync(w.Tenant, "prescription.slip_handed_over", "prescription_slip", slip.Id, r.At.P));

        var handover = SlipEntry(await RxEntryAsync(w, r), slip.Id)["handover"]!;
        Assert.Equal(w.S.ClerkStaffId.ToString(), (string)handover["handedBy"]!["staffId"]!);
        Assert.Equal("架空 事務一", (string)handover["handedBy"]!["displayName"]!);
        Assert.Equal(Current, await StatusOfSlipAsync(w, r, slip.Id)); // 渡しても今の紙のまま
    }

    [Fact]
    [Trait("Req", "REQ-511-5")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS20_PS36_a_request_id_cannot_be_reused_for_another_slip_or_another_outcome_and_a_resent_settlement_is_200()
    {
        var (w, r, slip) = await PrintedAsync();
        var other = await FinalizedAsync(w, await VisitAsync(w, 2));
        var otherSlip = await IssueOkAsync(w, other);

        var handed = Guid.NewGuid();
        await OkAsync(await HandOverAsync(w.Clerk, slip.Id, r.At, handed), HttpStatusCode.OK);
        await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, otherSlip.Id, other.At, handed), "request-id-reused", denied: false);

        var settled = Guid.NewGuid();
        var first = await OkAsync(await SettleAsync(w.Clerk, slip.Id, r.At, "retrieved", requestId: settled), HttpStatusCode.OK);
        Assert.Equal(slip.Id, (string)first["slipId"]!);
        Assert.NotNull(first["settledAt"]);
        var again = await OkAsync(await SettleAsync(w.Clerk, slip.Id, r.At, "retrieved", requestId: settled), HttpStatusCode.OK); // 状態はもう settled だが送り直しは通る
        Assert.Equal((string)first["settledAt"]!, (string)again["settledAt"]!);
        await AssertRefusedAsync(w, () => SettleAsync(w.Clerk, slip.Id, r.At, "pharmacy_notified", requestId: settled), "request-id-reused", denied: false);
        await AssertRefusedAsync(w, () => SettleAsync(w.Clerk, otherSlip.Id, other.At, "retrieved", requestId: settled), "request-id-reused", denied: false);
        await AssertRefusedAsync(w, () => SettleAsync(w.Clerk, slip.Id, r.At, "retrieved"), "slip-already-settled", denied: false);
        Assert.Equal(1, await AuditTargetAsync(w.Tenant, "prescription.slip_settled", "prescription_slip", slip.Id, r.At.P));
    }

    [Fact]
    [Trait("Req", "REQ-511-5")]
    public async Task PS20_two_simultaneous_handovers_and_settlements_record_one_each()
    {
        var (w, r, slip) = await PrintedAsync();
        var handovers = await Task.WhenAll(HandOverAsync(w.Clerk, slip.Id, r.At), HandOverAsync(w.Physician, slip.Id, r.At));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], handovers.Select(x => x.StatusCode).Order());
        var settlements = await Task.WhenAll(SettleAsync(w.Clerk, slip.Id, r.At, "retrieved"), SettleAsync(w.Physician, slip.Id, r.At));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], settlements.Select(x => x.StatusCode).Order());
        await AssertSlipRowsAsync(w.Tenant, 1, 1, 1, 0);
    }

    // ======================= PS-21・PS-22 =======================

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-511-5")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS21_a_replaced_an_outdated_a_cancelled_and_a_settled_slip_cannot_be_handed_over_and_the_state_is_told()
    {
        var (w, r, first) = await PrintedAsync();
        var second = await IssueOkAsync(w, r, "lost");
        Assert.Contains(Replaced, TextsOf(await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, first.Id, r.At), "slip-not-current")));

        var (v2, _) = await CorrectAsync(w, r);
        Assert.Contains(Outdated, TextsOf(await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, second.Id, r.At), "slip-not-current")));

        var third = await IssueOkAsync(w, v2, "correction");
        await OkAsync(await SettleAsync(w.Clerk, third.Id, r.At, "retrieved"), HttpStatusCode.OK);
        Assert.Contains(Settled, TextsOf(await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, third.Id, r.At), "slip-not-current")));

        var fourth = await IssueOkAsync(w, v2, "damaged");
        await CancelRxAsync(w, v2);
        Assert.Contains(Outdated, TextsOf(await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, fourth.Id, r.At), "slip-not-current")));
    }

    [Fact]
    [Trait("Req", "REQ-511-5")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS22_handover_and_settlement_with_another_patient_or_encounter_in_the_body_are_refused_with_a_denial()
    {
        var (w, r, slip) = await PrintedAsync();
        var at2 = await VisitAsync(w, 2);
        var otherSlip = await IssueOkAsync(w, await FinalizedAsync(w, at2));
        foreach (var wrong in new[] { at2, r.At with { P = at2.P }, r.At with { E = at2.E } })
        {
            await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, slip.Id, wrong), "prescription-context-mismatch");
            await AssertRefusedAsync(w, () => SettleAsync(w.Clerk, slip.Id, wrong), "prescription-context-mismatch");
        }

        await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, otherSlip.Id, r.At), "prescription-context-mismatch"); // P1 の画面で P1' の紙を渡す
        await AssertSlipRowsAsync(w.Tenant, 2, 0, 0, 0);
    }

    // ======================= PS-30・PS-31 =======================

    [Theory]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-405-4")]
    [Trait("Hazard", "HZ-010")]
    [Trait("Hazard", "HZ-560")]
    [InlineData("correct", true)]
    [InlineData("correct", false)]
    [InlineData("cancel", true)]
    [InlineData("cancel", false)]
    public async Task PS30_correcting_or_cancelling_a_printed_prescription_marks_only_its_encounter_whether_or_not_the_handover_was_recorded(string operation, bool handedOver)
    {
        var (w, r, slip) = await PrintedAsync();
        var at2 = await VisitAsync(w, 2); // 同じ読みの別の患者。刷ってあるが訂正しない
        var other = await FinalizedAsync(w, at2);
        await IssueOkAsync(w, other);
        if (handedOver) await OkAsync(await HandOverAsync(w.Clerk, slip.Id, r.At), HttpStatusCode.OK);
        Assert.Equal((false, false), await ListMarksAsync(w, r.At.E));

        var response = operation == "cancel" ? await CancelRxAsync(w, r) : (await CorrectAsync(w, r)).Response;
        Assert.True(response["printedSlipAffected"]!.GetValue<bool>());
        Assert.Equal((true, true), await ListMarksAsync(w, r.At.E));
        Assert.Equal((false, false), await ListMarksAsync(w, at2.E));

        var entry = await RxEntryAsync(w, r);
        Assert.Equal(operation == "cancel" ? "cancelled" : Current, (string)entry["state"]!);
        Assert.True(entry["settlementRequired"]!.GetValue<bool>());
        Assert.Equal(operation == "correct", entry["newVersionPending"]!.GetValue<bool>()); // 取消では刷り待ちにならない
        var paper = SlipEntry(entry, slip.Id);
        Assert.Equal(Outdated, (string)paper["status"]!);
        Assert.Equal(handedOver, paper["handover"] is not null);
        Assert.Equal("架空 医師一", TextsOf(entry["outdatedBy"]).Single(t => t.StartsWith("架空", StringComparison.Ordinal)));
        var attention = (await AttentionOfAsync(w, r.Rx))!;
        Assert.Equal(handedOver ? "recorded" : "not-recorded", (string)attention["slips"]!.AsArray().Single()!["handover"]!);
    }

    [Fact]
    [Trait("Req", "REQ-405-2")]
    public async Task PS30_correcting_or_cancelling_an_unprinted_prescription_tells_that_no_slip_is_affected()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var (v2, corrected) = await CorrectAsync(w, r);
        Assert.False(corrected["printedSlipAffected"]!.GetValue<bool>());
        Assert.False((await CancelRxAsync(w, v2))["printedSlipAffected"]!.GetValue<bool>());
        Assert.Equal((false, false), await ListMarksAsync(w, at.E));
    }

    [Fact]
    [Trait("Req", "REQ-405-2")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS30_a_second_correction_with_no_newly_outdated_slip_does_not_say_a_slip_is_affected()
    {
        // 4.3：その操作で outdated になった発行だけを数える。版2を刷らずに版3へ訂正しても、紙は増えていない（NewVersionPending だけでは真にしない）
        var (w, r, slip) = await PrintedAsync();
        var (v2, first) = await CorrectAsync(w, r);
        Assert.True(first["printedSlipAffected"]!.GetValue<bool>());
        await OkAsync(await SettleAsync(w.Clerk, slip.Id, r.At), HttpStatusCode.OK);
        var (_, second) = await CorrectAsync(w, v2);
        Assert.False(second["printedSlipAffected"]!.GetValue<bool>());
        Assert.Equal((true, false), await ListMarksAsync(w, r.At.E));
    }

    [Theory]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-405-4")]
    [Trait("Hazard", "HZ-561")]
    [InlineData("retrieved")]
    [InlineData("pharmacy_notified")]
    public async Task PS31_settling_the_old_slip_clears_the_mark_even_without_a_recorded_handover_and_printing_the_new_version_alone_does_not(string outcome)
    {
        var (w, r, slip) = await PrintedAsync();
        var (v2, _) = await CorrectAsync(w, r);
        var next = await IssueOkAsync(w, v2, "correction");
        Assert.Equal((true, false), await FlagsAsync(w, r));
        Assert.Equal((true, true), await ListMarksAsync(w, r.At.E));

        var settled = await OkAsync(await SettleAsync(w.Clerk, slip.Id, r.At, outcome, "架空の補足：薬局の担当へ"), HttpStatusCode.OK); // 交付の記録がない紙にも記録できる
        Assert.False(settled["currentSlipSettled"]!.GetValue<bool>());
        Assert.Equal((false, false), await FlagsAsync(w, r));
        Assert.Equal((false, false), await ListMarksAsync(w, r.At.E));
        var entry = await RxEntryAsync(w, r);
        var record = SlipEntry(entry, slip.Id)["settlement"]!;
        Assert.Equal((outcome, "架空の補足：薬局の担当へ", w.S.ClerkStaffId.ToString()), ((string)record["outcome"]!, (string)record["note"]!, (string)record["settledBy"]!["staffId"]!));
        Assert.Equal(Settled, (string)SlipEntry(entry, slip.Id)["status"]!);
        Assert.Equal(Current, (string)SlipEntry(entry, next.Id)["status"]!);
        Assert.False(await AuditRowsContainAsync(w.Tenant, "架空の補足")); // 補足は監査に出さない（9.2）
        AssertLogsDoNotContain("架空の補足");
    }

    [Theory]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-405-2")]
    [Trait("Req", "REQ-405-4")]
    [Trait("Hazard", "HZ-561")]
    [InlineData(true, "pharmacy_notified")]
    [InlineData(false, "retrieved")]
    public async Task PS30_PS31_after_a_correction_to_inside_dispensing_the_old_slip_is_listed_and_settling_it_clears_the_marks(bool handedOver, string outcome)
    {
        // 8.1：発行のある処方は、院内へ訂正した後も返す。返さないと、知らせが出ているのに始末を記録する紙が画面に出ない（二重の調剤につながる）
        var (w, r, slip) = await PrintedAsync();
        var neverPrinted = await FinalizedAsync(w, r.At); // 一度も刷らずに院内へ訂正した処方。8.1 に出ない
        await CorrectAsync(w, neverPrinted, "inside");
        if (handedOver) await OkAsync(await HandOverAsync(w.Clerk, slip.Id, r.At), HttpStatusCode.OK);

        var (inside, response) = await CorrectAsync(w, r, "inside");
        Assert.True(response["printedSlipAffected"]!.GetValue<bool>());
        Assert.Equal((true, true), await ListMarksAsync(w, r.At.E));
        var item = (await AttentionOfAsync(w, r.Rx))!;
        Assert.Equal((slip.Id, handedOver ? "recorded" : "not-recorded"),
            ((string)item["slips"]!.AsArray().Single()!["slipId"]!, (string)item["slips"]![0]!["handover"]!));

        var list = await SlipsOfOkAsync(w.Clerk, (string)item["encounterId"]!); // 一覧（8.3）の件から、その受付の 8.1 を開く
        Assert.Equal([r.Rx], list["prescriptions"]!.AsArray().Select(x => (string)x!["prescriptionId"]!));
        var entry = RxEntry(list, r.Rx);
        Assert.Equal((inside.V, 2, Current), ((string)entry["versionId"]!, (int)entry["versionNumber"]!, (string)entry["state"]!));
        Assert.Equal((true, false), (entry["settlementRequired"]!.GetValue<bool>(), entry["newVersionPending"]!.GetValue<bool>()));
        Assert.Equal((false, "not-printed"), (entry["printable"]!.GetValue<bool>(), (string)entry["slipStatus"]!));
        Assert.Contains("not-outside-dispensing", BlockersOf(entry).Select(b => b.Code));
        Assert.Contains("架空 医師一", TextsOf(entry["outdatedBy"]));
        var paper = SlipEntry(entry, slip.Id);
        Assert.Equal((Outdated, handedOver), ((string)paper["status"]!, paper["handover"] is not null));
        await AssertRefusedAsync(w, () => IssueAsync(w.Clerk, inside, "correction"), "not-outside-dispensing", denied: false);

        await OkAsync(await SettleAsync(w.Clerk, (string)paper["slipId"]!, r.At, outcome), HttpStatusCode.OK);
        Assert.Null(await AttentionOfAsync(w, r.Rx));
        Assert.Equal((false, false), await ListMarksAsync(w, r.At.E));
        Assert.Equal((false, false), await FlagsAsync(w, r)); // 始末の後も 8.1 に残り、始末の記録を読める
        Assert.Equal(Settled, await StatusOfSlipAsync(w, r, slip.Id));
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-561")]
    public async Task Settling_the_current_slip_is_allowed_and_tells_that_no_valid_slip_remains()
    {
        var (w, r, slip) = await PrintedAsync();
        var settled = await OkAsync(await SettleAsync(w.Clerk, slip.Id, r.At, "retrieved"), HttpStatusCode.OK);
        Assert.True(settled["currentSlipSettled"]!.GetValue<bool>());
        Assert.Equal((false, false), await FlagsAsync(w, r));
        Assert.Equal("not-printed", (string)(await RxEntryAsync(w, r))["slipStatus"]!);
        var again = await IssueOkAsync(w, r, "damaged"); // 同じ版の再発行で刷り直せる
        Assert.Equal(2, again.IssueNumber);
        Assert.Equal("printed", (string)(await RxEntryAsync(w, r))["slipStatus"]!);
    }

    [Theory]
    [Trait("Req", "REQ-511-4")]
    [InlineData("outcome", null)]
    [InlineData("outcome", "\"thrown_away\"")]
    [InlineData("note", "\"　\"")]
    [InlineData("note", "\"補足\\u202e\"")]
    [InlineData("requestId", null)]
    [InlineData("patientId", null)]
    [InlineData("printed", "true")]
    public async Task Input_errors_in_the_settlement_body_are_400_and_write_nothing(string key, string? json)
    {
        var (w, r, slip) = await PrintedAsync();
        var body = SlipActionBody(r.At);
        body["outcome"] = "retrieved";
        if (json is null) body.Remove(key); else body[key] = JsonNode.Parse(json);
        var response = await w.Clerk.PostAsync($"{Slips}/{slip.Id}/settlement", body);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{key}={json}：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        body["outcome"] = "retrieved";
        body["note"] = new string('あ', 201);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Clerk.PostAsync($"{Slips}/{slip.Id}/settlement", body)).StatusCode);
        await AssertSlipRowsAsync(w.Tenant, 1, 0, 0, 0);
    }

    // ======================= PS-34・PS-35 =======================

    [Fact]
    [Trait("Req", "REQ-511-5")]
    [Trait("Hazard", "HZ-141")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS34_a_slip_cannot_be_handed_over_while_the_prescription_is_being_corrected()
    {
        var (w, r, slip) = await PrintedAsync();
        var c = await StartCorrectingAsync(w, r);
        await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, slip.Id, r.At), "correction-in-progress");
        var entry = await RxEntryAsync(w, r);
        Assert.Equal(Current, (string)SlipEntry(entry, slip.Id)["status"]!); // 訂正の下書きだけでは古い紙にならない
        Assert.False(entry["settlementRequired"]!.GetValue<bool>());
        Assert.Contains("架空 医師一", TextsOf(entry["correctionInProgress"]));
        Assert.Contains("correction-in-progress", BlockersOf(entry).Select(b => b.Code));
        await DiscardCorrectingAsync(w, r, c);
        await OkAsync(await HandOverAsync(w.Clerk, slip.Id, r.At), HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-511-5")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS34_after_the_correction_is_finalized_the_slip_is_outdated_and_only_a_settlement_can_be_recorded()
    {
        var (w, r, slip) = await PrintedAsync();
        await FinishCorrectingAsync(w, r, await StartCorrectingAsync(w, r));
        Assert.Equal(Outdated, await StatusOfSlipAsync(w, r, slip.Id));
        await AssertRefusedAsync(w, () => HandOverAsync(w.Clerk, slip.Id, r.At), "slip-not-current");
        await OkAsync(await SettleAsync(w.Clerk, slip.Id, r.At, "pharmacy_notified"), HttpStatusCode.OK);
    }

    [Theory]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-561")]
    [InlineData("lost")]
    [InlineData("print_failed")]
    public async Task PS35_every_slip_of_the_old_version_including_the_replaced_one_must_be_settled_after_a_correction(string cause)
    {
        var (w, r, first) = await PrintedAsync();
        var second = await IssueOkAsync(w, r, cause);
        Assert.Equal((Replaced, Current), (await StatusOfSlipAsync(w, r, first.Id), await StatusOfSlipAsync(w, r, second.Id)));
        Assert.Equal((false, false), await FlagsAsync(w, r)); // 同じ版の再発行だけでは始末を求めない

        await CorrectAsync(w, r);
        Assert.Equal((Outdated, Outdated), (await StatusOfSlipAsync(w, r, first.Id), await StatusOfSlipAsync(w, r, second.Id)));
        Assert.True((await FlagsAsync(w, r)).Settlement);
        Assert.Equal(2, (await AttentionOfAsync(w, r.Rx))!["slips"]!.AsArray().Count);

        await OkAsync(await SettleAsync(w.Clerk, second.Id, r.At, "pharmacy_notified"), HttpStatusCode.OK);
        Assert.True((await FlagsAsync(w, r)).Settlement); // 残りの1枚が消えるまで消えない
        Assert.True((await ListMarksAsync(w, r.At.E)).Settlement);
        await OkAsync(await SettleAsync(w.Clerk, first.Id, r.At, "retrieved"), HttpStatusCode.OK);
        Assert.False((await FlagsAsync(w, r)).Settlement);
        Assert.False((await ListMarksAsync(w, r.At.E)).Settlement);
    }

    // ======================= 控え（7.5）と受付の処方箋の一覧（8.1） =======================

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-565")]
    public async Task The_copy_shows_the_stored_document_is_not_printable_not_cached_and_leaves_a_view_audit()
    {
        var (w, r, slip) = await PrintedAsync();
        var viewed = await CountAuditAsync(w.Tenant, "patient.viewed", r.At.P);
        var response = await w.Clerk.GetAsync($"{Slips}/{slip.Id}");
        AssertNoStore(response);
        var copy = await OkAsync(response, HttpStatusCode.OK);
        Assert.Equal((r.Rx, r.At.P, r.At.E), ((string)copy["prescriptionId"]!, (string)copy["patientId"]!, (string)copy["encounterId"]!));
        Assert.False(copy["printable"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(slip.Document, copy["document"]));
        Assert.Equal(viewed + 1, await CountAuditAsync(w.Tenant, "patient.viewed", r.At.P));

        // 刷った後に患者の氏名と医療機関の情報が変わっても、控えは刷った紙のまま（3.10・6.8）
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(w.Clerk, r.At.P, await OpenAsync(w.Clerk, r.At.P), name: "架空　改太郎", reason: "試験用の訂正")).StatusCode);
        await RecordFacilityAsync(w.Admin, 1, "架空新内科", "架空県架空市架空町9-9");
        await CorrectAsync(w, r);
        var later = await OkAsync(await w.Clerk.GetAsync($"{Slips}/{slip.Id}"), HttpStatusCode.OK);
        Assert.True(JsonNode.DeepEquals(slip.Document, later["document"]), "控えの写しが、後の変更で変わった");
        Assert.Contains(Outdated, TextsOf(later));
    }

    [Fact]
    [Trait("Req", "REQ-511-1")]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-562")]
    public async Task The_list_of_an_encounter_shows_its_outside_prescriptions_with_a_preview_equal_to_what_is_printed_and_nothing_of_others()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var other = await FinalizedAsync(w, await VisitAsync(w, 2));
        var outside = await FinalizedAsync(w, at, StandardLine(w.M, 1, "1"), InsulinLine(w.M, 2));
        var inside = await FinalizedInsideAsync(w, at);
        var (draft, _) = await CreateRxOkAsync(w.Physician, at.E, at.P);
        var cancelledUnprinted = await FinalizedAsync(w, at);
        await CancelRxAsync(w, cancelledUnprinted);

        var response = await SlipsOfAsync(w.Clerk, at.E);
        AssertNoStore(response);
        var list = await OkAsync(response, HttpStatusCode.OK);
        Assert.Equal((at.E, at.P), ((string)list["encounterId"]!, (string)list["patientId"]!));
        var ids = list["prescriptions"]!.AsArray().Select(x => (string)x!["prescriptionId"]!).ToList();
        Assert.Equal([outside.Rx], ids); // 発行のない院内・下書き・発行のない取消・別の患者の処方は出ない
        Assert.DoesNotContain(new[] { inside.Rx, draft, cancelledUnprinted.Rx, other.Rx }, ids.Contains);
        Assert.Equal(("no-insurance", "ok"), (InsuranceState(list), (string)list["facilityProfile"]!));

        var entry = RxEntry(list, outside.Rx);
        Assert.Equal((outside.V, 1, Current, "not-printed", true),
            ((string)entry["versionId"]!, (int)entry["versionNumber"]!, (string)entry["state"]!, (string)entry["slipStatus"]!, entry["printable"]!.GetValue<bool>()));
        Assert.Empty(BlockersOf(entry));
        Assert.Empty(entry["slips"]!.AsArray());
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[0]); // 読むだけでは発行しない

        var preview = entry["preview"]!;
        var document = (await IssueOkAsync(w, outside)).Document;
        foreach (var key in new[] { "patient", "insurance", "facility", "prescriber", "slipDate", "slipDateText", "pages", "remarks", "reissue" })
            Assert.True(JsonNode.DeepEquals(preview[key], document[key]), $"preview の {key} が、刷った写しと違う");
    }
}
