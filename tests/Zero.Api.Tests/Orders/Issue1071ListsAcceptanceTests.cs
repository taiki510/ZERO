using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の訂正・取消の画面が読む一覧の項目と並び、訂正の作成の同時の二重送り（docs/specs/prescriptions-ui.md 14.15 の1〜5、#1071 のコメントの R1）。
/// 実装前の受入試験（Status=Pending）。
/// </summary>
public sealed class Issue1071ListsAcceptanceTests : Issue1071Base
{
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-136")]
    public async Task L1_the_order_of_finalized_prescriptions_stays_the_order_of_their_first_finalization_after_corrections_and_a_cancellation()
    {
        // カードの順と番号が訂正の直後に入れ替わり、別の処方を取消すのを防ぐ（14.15 の3、R1）
        var (s, m, p, e) = await OneEncounterAsync();
        var (rx1, a1) = await FinalizedRxAsync(s, m, p, e, "1");
        var (rx2, b1) = await FinalizedRxAsync(s, m, p, e, "2");
        var (rx3, _) = await FinalizedRxAsync(s, m, p, e, "3");
        string[] order = [rx1, rx2, rx3];
        Assert.Equal(order, FinalizedIds(await ListRxOkAsync(s.Physician, e)));

        var a2 = await CorrectOkAsync(s, m, rx1, p, e, a1, "4");
        Assert.Equal(order, FinalizedIds(await ListRxOkAsync(s.Physician, e)));
        await CorrectOkAsync(s, m, rx2, p, e, b1, "5");
        await CorrectOkAsync(s, m, rx1, p, e, a2, "6");
        var list = await ListRxOkAsync(s.Physician, e);
        Assert.Equal(order, FinalizedIds(list));
        Assert.Equal([3, 2, 1], list["finalized"]!.AsArray().Select(i => (int)i!["versionNumber"]!).ToArray());

        var v = (string)list["finalized"]!.AsArray()[1]!["versionId"]!;
        await CancelRxOkAsync(s.Physician, rx2, p, e, v);
        Assert.Equal([rx1, rx3], FinalizedIds(await ListRxOkAsync(s.Physician, e)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    public async Task L2_the_prescription_list_of_an_encounter_tells_who_is_reading_it()
    {
        // 14.15 の4：書き手かどうかを、氏名でなく職員の ID で決めるため
        var (s, _, _, e, _, _) = await OneFinalizedAsync();
        var (other, otherStaff) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師一", Role.Physician); // 同じ氏名の別の医師

        var mine = await ListRxOkAsync(s.Physician, e);
        var theirs = await ListRxOkAsync(other, e);

        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string?)mine["viewerStaffId"]);
        Assert.Equal((string?)mine["viewerStaffId"], (string?)mine["finalized"]!.AsArray().Single()!["author"]!["staffId"]);
        Assert.Equal(otherStaff.StaffId.ToString(), (string?)theirs["viewerStaffId"]);
        Assert.NotEqual((string?)theirs["viewerStaffId"], (string?)theirs["finalized"]!.AsArray().Single()!["author"]!["staffId"]);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-140")]
    [Trait("Hazard", "HZ-141")]
    public async Task L3_a_draft_copied_from_a_prescription_shows_that_its_source_is_being_corrected_until_the_correction_is_closed()
    {
        // 14.15 の5。形は finalized の各件と同じ（author・versionNumber。なければ null）
        var (s, m, p, e, rx, v1) = await OneFinalizedAsync();
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        var (copy, _) = await CreateRxOkAsync(s.Physician, e2, p, copyFromVersionId: v1);
        async Task<JsonNode> CopiedFrom() => (await ListRxOkAsync(s.Physician, e2))["myDrafts"]!.AsArray().Single(d => (string)d!["prescriptionId"]! == copy)!["copiedFrom"]!;
        Assert.Null((await CopiedFrom())["correctionInProgress"]);

        var c = await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1, "3");
        var mark = (await CopiedFrom())["correctionInProgress"];
        Assert.NotNull(mark);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string?)mark["author"]!["staffId"]);
        Assert.Equal(2, (int)mark["versionNumber"]!);

        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx, p, e, c)).StatusCode);
        Assert.Null((await CopiedFrom())["correctionInProgress"]);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-141")]
    [Trait("Hazard", "HZ-011")]
    public async Task L4_open_corrections_carry_the_birth_date_and_the_same_kana_mark_of_the_facility_and_no_other_identity()
    {
        // 14.15 の1：同じ読みの患者を見分けて開くため。住所・電話番号・理由・処方の中身は返さない（patients.md 5節）
        var (s, m, p1, e1, _, _) = await TwoPatientsAsync(); // P1・P1' は同じ読み
        var alone = Person(3);
        alone["name"] = "試験　花子";
        alone["nameKana"] = "シケン　ハナコ";
        var p3 = await RegisterOkAsync(s.Clerk, alone);
        var e3 = await CreateOkAsync(s.Clerk, CreateBody(p3.Id, s));
        // 別の医療機関にだけ、同じ読み（シケン　ハナコ）の患者がいる
        var facility = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var elsewhere = Person(4);
        elsewhere["nameKana"] = "シケン　ハナコ";
        await RegisterOkAsync(facility.Clerk, elsewhere);

        foreach (var (p, e) in new[] { (p1, e1), (p3.Id, e3) })
        {
            var (rx, v1) = await FinalizedRxAsync(s, m, p, e);
            await StartAndSaveCorrectionAsync(s, m, rx, p, e, v1);
        }

        var response = await s.Physician.GetAsync($"{Rx}/open-corrections");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        var items = JsonNode.Parse(raw)!["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        var first = items.Single(i => (string)i!["patientId"]! == p1)!;
        Assert.Equal("1980-04-02", (string?)first["birthDate"]);
        Assert.True((bool?)first["hasSameKana"]);
        var second = items.Single(i => (string)i!["patientId"]! == p3.Id)!;
        Assert.Equal("1980-04-04", (string?)second["birthDate"]);
        Assert.False((bool?)second["hasSameKana"]); // 別の医療機関の患者を数えない
        foreach (var hidden in new[] { "架空県架空市1-2-3", "000-0000-0001", "000-0000-0003", DrugAName, ReasonOk })
            Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal);
        Assert.Empty(await OpenCorrectionsAsync(facility.Physician));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task L5_starting_the_same_correction_twice_at_the_same_time_creates_one_draft_and_answers_both_with_it()
    {
        // 14.15 の2（#636 の1）：同じ requestId の同時の二重送り。処方を変えて8回。
        // 今の実装でも受付の行のロックで1件ずつになり通るので、Pending にしない（回帰の試験）
        var (s, m, p, e) = await OneEncounterAsync();
        for (var i = 0; i < 8; i++)
        {
            var (rx, v1) = await FinalizedRxAsync(s, m, p, e, "1");
            var requestId = Guid.NewGuid();
            var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => StartCorrectionAsync(s.Physician, rx, p, e, v1, requestId)));
            Assert.Equal([200, 200, 200, 201], responses.Select(r => (int)r.StatusCode).Order().ToArray());
            foreach (var response in responses)
            {
                var json = (await JsonOf(response))!;
                Assert.Equal((rx, 2, 1, 1), ((string)json["prescriptionId"]!, (int)json["versionNumber"]!, (int)json["attemptNumber"]!, (int)json["revision"]!));
            }

            Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.prescription_draft WHERE prescription_id = @r AND version_number = 2", ("r", Guid.Parse(rx))));
        }
    }
}
