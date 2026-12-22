using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 訂正の後の版の紙を出さない記録と、新しい版の刷り待ちの受入試験（#541、リスクA。prescription-slips.md 3.13・4.3・7.7、12.1 の PS-37・PS-46）。実装より先に qa が書いた。
/// DB の側（PS-46 の DB）は <c>Issue541SlipDatabaseTests</c>。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue541SlipWaiverTests : Issue541SlipTestBase
{
    private const string Note = "架空の補足：薬局と電話で確認";

    private async Task<JsonNode> AssertRefusedAsync(World w, Func<Task<HttpResponseMessage>> send, string code, bool denied = true)
    {
        var rows = await SlipRowsAsync(w.Tenant);
        var denials = await DenialsAsync(w.Tenant);
        var json = await ProblemAsync(await send(), HttpStatusCode.Conflict, code);
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        if (denied) Assert.True(await DenialsAsync(w.Tenant) > denials, $"{code} の拒否の記録が残っていない（9.2）");
        return json;
    }

    /// <summary>版1を刷り、版2へ訂正した処方（刷り待ち）。</summary>
    private static async Task<(RxOf V1, RxOf V2, Slip Slip)> PendingAsync(World w, Visit at)
    {
        var v1 = await FinalizedAsync(w, at);
        var slip = await IssueOkAsync(w, v1);
        var (v2, _) = await CorrectAsync(w, v1);
        return (v1, v2, slip);
    }

    // ======================= PS-46 =======================

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Req", "REQ-405-2")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS46_the_physician_records_once_that_the_corrected_version_is_not_issued_and_resending_is_200()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var (_, v2, _) = await PendingAsync(w, at);
        var requestId = Guid.NewGuid();
        var body = await OkAsync(await WaiveAsync(w.Physician, v2, "pharmacy_inquiry", Note, requestId), HttpStatusCode.OK);
        Assert.Equal((v2.Rx, v2.V), ((string)body["prescriptionId"]!, (string)body["versionId"]!));
        Assert.NotNull(body["recordedAt"]);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.prescription_slip_waiver
            WHERE version_id = @v AND tenant_id = @t AND prescription_id = @r AND patient_id = @p AND version_number = 2 AND reason = 'pharmacy_inquiry' AND note = @n
              AND recorded_by = @by AND recorded_at > now() - interval '5 minutes' AND recorded_at <= now()
            """, ("v", Guid.Parse(v2.V)), ("t", w.Tenant.Id), ("r", Guid.Parse(v2.Rx)), ("p", Guid.Parse(at.P)), ("n", Note), ("by", w.S.PhysicianStaff.StaffId)));
        Assert.Equal(1, await AuditTargetAsync(w.Tenant, "prescription.slip_waived", "prescription_version", v2.V, at.P));
        Assert.False(await AuditRowsContainAsync(w.Tenant, "架空の補足"));
        AssertLogsDoNotContain("架空の補足");

        var again = await OkAsync(await WaiveAsync(w.Physician, v2, "pharmacy_inquiry", Note, requestId), HttpStatusCode.OK); // 記録の後でも、送り直しは通る
        Assert.True(JsonNode.DeepEquals(body, again));
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, v2, "not_handed_to_patient", Note, requestId), "request-id-reused", denied: false);
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, v2, "pharmacy_inquiry", "架空の補足：別の文", requestId), "request-id-reused", denied: false);
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, v2, "pharmacy_inquiry", null, requestId), "request-id-reused", denied: false);
        var (_, otherV2, _) = await PendingAsync(w, await VisitAsync(w, 2));
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, otherV2, "pharmacy_inquiry", Note, requestId), "request-id-reused", denied: false);
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, v2, "pharmacy_inquiry", Note), "slip-waiver-already-recorded");
        Assert.Equal(1, await AuditTargetAsync(w.Tenant, "prescription.slip_waived", "prescription_version", v2.V, at.P));

        var waiver = (await RxEntryAsync(w, v2))["slipWaiver"]!;
        Assert.Equal(("pharmacy_inquiry", Note, "架空 医師一"), ((string)waiver["reason"]!, (string)waiver["note"]!, (string)waiver["recordedBy"]!["displayName"]!));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS46_only_a_physician_can_record_it_and_a_wrong_patient_in_a_refused_request_is_not_counted_as_a_mix_up()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, 1);
        var other = await VisitAsync(w, 2);
        var (_, v2, _) = await PendingAsync(w, at);
        var nurse = await LoginAsync(w.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var dietitian = await LoginAsync(w.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        Assert.Equal(HttpStatusCode.OK, (await PutSettingAsync(w.Admin, "staff.prescription_print_roles", new[] { "nurse" })).StatusCode); // 印刷を許しても、この記録は許されない
        var rows = await SlipRowsAsync(w.Tenant);
        var mismatches = await MismatchDenialsAsync(w.Tenant);
        foreach (var browser in new[] { w.Clerk, nurse, dietitian })
            foreach (var target in new[] { at, other })
                Assert.Equal(HttpStatusCode.Forbidden, (await WaiveAsync(browser, v2 with { At = target })).StatusCode);
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        Assert.Equal(mismatches, await MismatchDenialsAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS46_another_patient_an_old_version_and_an_open_correction_are_refused()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, 1);
        var other = await VisitAsync(w, 2);
        var (v1, v2, _) = await PendingAsync(w, at);
        foreach (var wrong in new[] { other, at with { P = other.P }, at with { E = other.E } })
        {
            var mismatches = await MismatchDenialsAsync(w.Tenant);
            await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, v2 with { At = wrong }), "prescription-context-mismatch");
            Assert.Equal(mismatches + 1, await MismatchDenialsAsync(w.Tenant));
        }

        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, v1), "version-not-latest");
        var c = await StartCorrectingAsync(w, v2);
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, v2), "correction-in-progress");
        await DiscardCorrectingAsync(w, v2, c);
        await OkAsync(await WaiveAsync(w.Physician, v2), HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS46_it_cannot_be_recorded_where_no_new_slip_is_pending()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);

        var never = await FinalizedAsync(w, at); // 一度も刷っていない
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, never), "slip-waiver-not-applicable");
        var (neverV2, _) = await CorrectAsync(w, never); // 一度も刷っていない処方の訂正
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, neverV2), "slip-waiver-not-applicable");

        await IssueOkAsync(w, neverV2); // 今の版をもう刷った
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, neverV2), "slip-waiver-not-applicable");

        var (_, cancelled, _) = await PendingAsync(w, at);
        await CancelRxAsync(w, cancelled);
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, cancelled), "prescription-cancelled");

        var printed = await FinalizedAsync(w, at);
        await IssueOkAsync(w, printed);
        var (inside, _) = await CorrectAsync(w, printed, "inside");
        await AssertRefusedAsync(w, () => WaiveAsync(w.Physician, inside), "not-outside-dispensing");
    }

    [Theory]
    [Trait("Req", "REQ-511-3")]
    [InlineData("other", null)]
    [InlineData("other", "　 ")]
    [InlineData("no_need", "架空の補足")]
    [InlineData("pharmacy_inquiry", "補足\u202e")]
    public async Task PS46_other_needs_a_note_and_malformed_input_is_400(string reason, string? note)
    {
        var w = await WorldAsync();
        var (_, v2, _) = await PendingAsync(w, await VisitAsync(w));
        Assert.Equal(HttpStatusCode.BadRequest, (await WaiveAsync(w.Physician, v2, reason, note)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await WaiveAsync(w.Physician, v2, "other", new string('あ', 201))).StatusCode);
        Assert.Equal(0, (await SlipRowsAsync(w.Tenant))[3]);
        await OkAsync(await WaiveAsync(w.Physician, v2, "other", Note), HttpStatusCode.OK);
    }

    // ======================= PS-37 =======================

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-405-2")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS37_the_pending_new_version_stays_after_settling_the_old_slip_until_the_new_version_is_printed()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var (_, v2, slip) = await PendingAsync(w, at);
        Assert.Equal((true, true), await FlagsAsync(w, v2));
        await OkAsync(await SettleAsync(w.Clerk, slip.Id, at, "retrieved"), HttpStatusCode.OK);
        Assert.Equal((false, true), await FlagsAsync(w, v2));
        Assert.Equal((true, false), await ListMarksAsync(w, at.E));
        await IssueOkAsync(w, v2, "correction");
        Assert.Equal((false, false), await FlagsAsync(w, v2));
        Assert.Equal((false, false), await ListMarksAsync(w, at.E));
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS37_a_correction_to_inside_dispensing_and_a_cancellation_do_not_leave_a_pending_print()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var first = await FinalizedAsync(w, at);
        await IssueOkAsync(w, first);
        await CorrectAsync(w, first, "inside");
        var item = (await AttentionOfAsync(w, first.Rx))!; // 院内に切り替えても、古い紙の始末は要る
        Assert.Equal((true, false), (item["settlementRequired"]!.GetValue<bool>(), item["newVersionPending"]!.GetValue<bool>()));

        var (_, second, _) = await PendingAsync(w, at);
        Assert.True((await AttentionOfAsync(w, second.Rx))!["newVersionPending"]!.GetValue<bool>());
        await CancelRxAsync(w, second); // 刷り待ちのまま取消すと、刷り待ちは消える
        Assert.False((await AttentionOfAsync(w, second.Rx))!["newVersionPending"]!.GetValue<bool>());
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Req", "REQ-405-4")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS37_after_a_pharmacy_inquiry_the_next_day_the_waiver_clears_the_pending_print_and_printing_it_needs_an_acknowledgement()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var v1 = await FinalizedAsync(w, at);
        var slip = await IssueOkAsync(w, v1);
        await OkAsync(await HandOverAsync(w.Clerk, slip.Id, at), HttpStatusCode.OK);
        await AgeAsync(w.Tenant, 1);

        var (v2, _) = await CorrectAsync(w, v1);
        await OkAsync(await SettleAsync(w.Clerk, slip.Id, at, "pharmacy_notified"), HttpStatusCode.OK);
        await OkAsync(await WaiveAsync(w.Physician, v2, "pharmacy_inquiry", Note), HttpStatusCode.OK);
        Assert.Equal((false, false), await FlagsAsync(w, v2));
        Assert.Null(await AttentionOfAsync(w, v2.Rx));
        Assert.Equal([1L, 1L, 1L, 1L], await SlipRowsAsync(w.Tenant)); // 紙を刷らせずに知らせが消える

        var refused = await AssertRefusedAsync(w, () => IssueAsync(w.Clerk, v2, "correction"), "slip-waived");
        Assert.Contains("pharmacy_inquiry", TextsOf(refused));
        Assert.DoesNotContain(TextsOf(refused), t => t.Contains("架空の補足", StringComparison.Ordinal)); // 補足は返さない（7.1 の4）
        await AssertRefusedAsync(w, () => IssueAsync(w.Clerk, v2, "correction", waiverAcknowledged: false), "slip-waived");
        await IssueOkAsync(w, v2, "correction", waiverAcknowledged: true);
        await IssueOkAsync(w, v2, "damaged"); // その版をもう刷っていれば、確かめの印は要らない
    }

    [Fact]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS37_the_waiver_belongs_to_one_version_and_a_further_correction_is_pending_again()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var (_, v2, _) = await PendingAsync(w, at);
        await OkAsync(await WaiveAsync(w.Physician, v2), HttpStatusCode.OK);
        Assert.False((await FlagsAsync(w, v2)).NewVersion);
        Assert.True((await FlagsAsync(w, v2)).Settlement); // 版1の紙の始末は、この記録では消えない（7.7）
        Assert.True((await ListMarksAsync(w, at.E)).Reissue);

        var (v3, _) = await CorrectAsync(w, v2, "outside", StandardLine(w.M, 1, "0.5"));
        Assert.True((await FlagsAsync(w, v3)).NewVersion);
        Assert.Null((await RxEntryAsync(w, v3))["slipWaiver"]);
        await IssueOkAsync(w, v3, "correction"); // 版3には出さないの記録がないので、確かめの印なしで刷れる
    }
}
