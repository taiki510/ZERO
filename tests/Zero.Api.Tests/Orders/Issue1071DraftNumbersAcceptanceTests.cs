using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 保存・確定の本文の版と試みの番号の照合（#1071 のコメント、PR #1077 の E1。HZ-136）。
/// revision は下書きごとに1から数え直すので、別のタブで下書きが入れ替わると、番号を照らさない保存・確定は、医師が見ていない下書きに届く。
/// 実装前の受入試験（Status=Pending）。
/// </summary>
public sealed class Issue1071DraftNumbersAcceptanceTests : Issue1071Base
{
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-136")]
    [InlineData("save")]
    [InlineData("finalize")]
    public async Task E1a_a_window_left_open_on_a_discarded_attempt_cannot_save_or_finalize_the_new_attempt_with_the_same_revision(string operation)
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        // タブA：試み1 を見ている
        var seenByA = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        // タブB：試み1 を破棄し、試み2 を同じ revision まで書く
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx, p, e, seenByA)).StatusCode);
        var liveOnB = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "9");
        Assert.Equal((2, 2, seenByA.Revision), (liveOnB.VersionNumber, liveOnB.AttemptNumber, liveOnB.Revision)); // revision は同じ
        var before = await StateOfAsync(s, rx);

        var stale = operation == "save"
            ? await SaveNumberedAsync(s.Physician, m, rx, p, e, seenByA, "5")
            : await FinalizeNumberedAsync(s.Physician, rx, p, e, seenByA);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(before, await StateOfAsync(s, rx));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant)); // 試み2 は確定されていない

        // 見ている番号で送れば通り、確定されるのは試み2 の中身
        var saved = await SaveNumberedOkAsync(s.Physician, m, rx, p, e, liveOnB, "9");
        await FinalizeNumberedOkAsync(s.Physician, rx, p, e, saved);
        var line = (await ListRxOkAsync(s.Physician, e))["finalized"]!.AsArray().Single()!["lines"]!.AsArray().Single()!;
        Assert.Equal(9m, Dec(line["dose"]!["amount"]));
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-136")]
    [InlineData("save")]
    [InlineData("finalize")]
    public async Task E1b_a_window_left_open_on_version_two_cannot_save_or_finalize_the_draft_of_version_three_with_the_same_revision(string operation)
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        // タブA：第2版の訂正の下書きを見ている
        var seenByA = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        // タブB：第2版を確定し、第3版の訂正を同じ revision まで書く
        var v2 = await FinalizeNumberedOkAsync(s.Physician, rx, p, e, seenByA);
        var liveOnB = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v2, "9");
        Assert.Equal((3, 1, seenByA.Revision), (liveOnB.VersionNumber, liveOnB.AttemptNumber, liveOnB.Revision));
        var before = await StateOfAsync(s, rx);
        var print = await VersionFingerprintAsync(v2);

        var stale = operation == "save"
            ? await SaveNumberedAsync(s.Physician, m, rx, p, e, seenByA, "5")
            : await FinalizeNumberedAsync(s.Physician, rx, p, e, seenByA); // 新しい requestId（別の操作）

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(before, await StateOfAsync(s, rx));
        Assert.Equal(print, await VersionFingerprintAsync(v2));
        Assert.Equal(2, await CountRxVersionsAsync(s.Tenant)); // 第3版は確定されていない

        await FinalizeNumberedOkAsync(s.Physician, rx, p, e, liveOnB);
        Assert.Equal(3, await CountRxVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-136")]
    public async Task E1c_the_first_draft_of_a_new_prescription_is_also_named_by_version_and_attempt()
    {
        var (s, m, p, e) = await OneEncounterAsync();
        var (rx, revision) = await CreateRxOkAsync(s.Physician, e, p);
        var draft = await SaveNumberedOkAsync(s.Physician, m, rx, p, e, new Correction(1, 1, revision), "1.5", reason: null); // 版1の下書きに訂正の理由はない
        var before = await StateOfAsync(s, rx);

        foreach (var wrong in new[] { draft with { VersionNumber = 2 }, draft with { AttemptNumber = 2 } })
        {
            Assert.Equal(HttpStatusCode.Conflict, (await SaveNumberedAsync(s.Physician, m, rx, p, e, wrong, "5", reason: null)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await FinalizeNumberedAsync(s.Physician, rx, p, e, wrong)).StatusCode);
            Assert.Equal(before, await StateOfAsync(s, rx));
        }

        await FinalizeNumberedOkAsync(s.Physician, rx, p, e, draft);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    public async Task E1d_malformed_numbers_are_400_and_write_nothing()
    {
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var c = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        c = await SaveNumberedOkAsync(s.Physician, m, rx, p, e, c, "3"); // 正しい番号は受け付ける（今は知らない項目の 400 になる）
        var before = await StateOfAsync(s, rx);

        foreach (var name in new[] { "versionNumber", "attemptNumber" })
            foreach (var bad in new JsonNode[] { JsonValue.Create(0), JsonValue.Create(-1), JsonValue.Create(1.5m), JsonValue.Create("2") })
            {
                var save = CorrectionSaveBody(p, e, c.Revision, ReasonOk, StandardLine(m, 1, "5"));
                save["versionNumber"] = c.VersionNumber;
                save["attemptNumber"] = c.AttemptNumber;
                save[name] = bad.DeepClone();
                Assert.Equal(HttpStatusCode.BadRequest, (await SaveRxAsync(s.Physician, rx, save)).StatusCode);

                var finalize = NumberedFinalizeBody(p, e, c);
                finalize[name] = bad.DeepClone();
                Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.PostAsync($"{Rx}/{rx}/finalize", finalize)).StatusCode);
            }

        Assert.Equal(before, await StateOfAsync(s, rx));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-136")]
    public async Task E1e_resending_the_same_finalize_after_version_three_was_started_returns_the_first_result_and_never_finalizes_version_three()
    {
        // 確定の結果が分からない間に、別のタブで次の訂正が始まっていた形。同じ requestId・同じ本文の確かめ直しは1回目の結果を返す
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var c = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        var requestId = Guid.NewGuid();
        var first = await FinalizeNumberedAsync(s.Physician, rx, p, e, c, requestId);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var v2 = (string)(await JsonOf(first))!["versionId"]!;
        await StartAndSaveCorrectionAsync(s, m, rx, p, e, v2, "9");
        var before = await StateOfAsync(s, rx);

        var again = await FinalizeNumberedAsync(s.Physician, rx, p, e, c, requestId);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(v2, (string)(await JsonOf(again))!["versionId"]!);
        Assert.Equal(before, await StateOfAsync(s, rx));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-136")]
    [Trait("Hazard", "HZ-011")]
    public async Task E1f_right_numbers_do_not_open_the_draft_to_another_patient_another_physician_or_another_facility()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (rx, v1) = await FinalizedRxAsync(s, m, p1, e1);
        var c = await StartAndSaveCorrectionAsync(s, m, rx, p1, e1, v1, "3");
        c = await SaveNumberedOkAsync(s.Physician, m, rx, p1, e1, c, "3");
        var other = await LoginAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var facility = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var before = await StateOfAsync(s, rx);

        foreach (var (patient, encounter) in new[] { (p2, e2), (p1, e2), (p2, e1) })
        {
            var save = await SaveNumberedAsync(s.Physician, m, rx, patient, encounter, c, "5");
            Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(save));
            var finalize = await FinalizeNumberedAsync(s.Physician, rx, patient, encounter, c);
            Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(finalize));
        }

        Assert.True((int)(await SaveNumberedAsync(other, m, rx, p1, e1, c, "5")).StatusCode is 403 or 409);
        Assert.True((int)(await FinalizeNumberedAsync(other, rx, p1, e1, c)).StatusCode is 403 or 409);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveNumberedAsync(facility.Physician, m, rx, p1, e1, c, "5")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FinalizeNumberedAsync(facility.Physician, rx, p1, e1, c)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await FinalizeNumberedAsync(s.Clerk, rx, p1, e1, c)).StatusCode);
        Assert.Equal(before, await StateOfAsync(s, rx));
    }
}
