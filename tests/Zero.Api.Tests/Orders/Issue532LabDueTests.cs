using System.Net;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 「本日の検査あり」（#532、リスクA。REQ-410 の5、設計メモ 3.2・6.6・7.4、11.1 の LO-6・LO-7）。実装より先に qa が書いた。
/// 「次回の受診時」の指示は、指示を出した受付の診療日より後の最初の診療日の、取消していない受付に当たる（同じ日の2つ目の受付は次回にしない）。
/// 受付一覧の labDueCount と看護師の画面の読み（7.4）が同じ規則であることを、中身でも確かめる。CASE-01-R7 の流れ（場面6）はこの規則の上に立つ。
/// </summary>
public sealed class Issue532LabDueTests : Issue532LabTestBase
{
    private async Task<string> EncounterOnAsync(Setup s, string patientId, int offsetDays, Guid? department = null)
    {
        var id = await CreateOkAsync(s.Clerk, CreateBody(patientId, s, department));
        if (offsetDays != 0) await ShiftServiceDateAsync(id, offsetDays);
        return id;
    }

    [Fact]
    [Trait("Req", "REQ-410-5")]
    [Trait("Req", "CASE-01-R7")]
    public async Task LO6_next_visit_order_marks_only_the_first_later_visit_day_of_the_same_patient_and_skips_cancelled_visits_other_patients_same_day_and_later_visits()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p1b = (await RegisterOkAsync(s.Clerk, Person(2))).Id; // 同じ読みの別の患者 P1'

        var d28 = await EncounterOnAsync(s, p1, -28);
        var d28Second = await EncounterOnAsync(s, p1, -28, s.Diabetes); // 指示を出した日と同じ日の2つ目の受付
        var (orderId, _) = await FinalizedLabAsync(s, m, p1, d28);
        var d14 = await EncounterOnAsync(s, p1, -14);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, d14, p1, "誤って受付")).StatusCode);
        var p1bToday = await EncounterOnAsync(s, p1b, 0);
        var later = await EncounterOnAsync(s, p1, 7); // 今日に作ってからずらすので、同じ診療科の今日の受付（d0）より先に作る（same-day-encounter-exists を避ける）
        var d0 = await EncounterOnAsync(s, p1, 0);
        var d0Second = await EncounterOnAsync(s, p1, 0, s.Diabetes);

        Assert.Equal(1, await LabDueCountAsync(s.Physician, d0));
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d0Second)); // 同じ日に複数あればすべて
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d14)); // 取消した受付
        Assert.Equal(0, await LabDueCountAsync(s.Physician, p1bToday)); // 別の患者
        Assert.Equal(0, await LabDueCountAsync(s.Physician, later)); // さらに後の受付
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d28Second)); // 指示と同じ日の2つ目の受付は「次回」にしない
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d28)); // 指示を出した受付そのものも「次回」ではない

        // 受付一覧（医事職員も読む）の行にも同じ数が出る。検査の名前は出ない
        var list = await ListAsync(s.Clerk);
        Assert.Equal(1, (int)RowOf(list, d0)!["labDueCount"]!);
        Assert.Equal(0, (int)RowOf(list, p1bToday)!["labDueCount"]!);
        var rawList = await (await s.Clerk.GetAsync(Enc)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("HbA1c", rawList, StringComparison.Ordinal);
        Assert.DoesNotContain(orderId, rawList, StringComparison.Ordinal);

        // 7.4：看護師の画面の読みは、同じ規則で当たる検査を中身つきで返す（件数が labDueCount と合う）
        var (nurse, _) = await StaffOfAsync(s.Tenant, Role.Nurse, 50);
        Assert.Equal(["HbA1c", "空腹時血糖"], await DueTestNamesAsync(nurse, d0));
        Assert.Equal(["HbA1c", "空腹時血糖"], await DueTestNamesAsync(s.Physician, d0Second));
        foreach (var none in new[] { d14, p1bToday, d28Second, later })
        {
            Assert.Empty(await DueTestNamesAsync(nurse, none));
        }

        // 指示した医師と指示の日を出す（間の受診で気づく手がかり。3.2）
        var due = (await JsonOf(await nurse.GetAsync($"{Enc}/{d0}/lab-orders/due")))!;
        Assert.Equal(p1, (string)due["patientId"]!);
        Assert.Equal(d0, (string)due["encounterId"]!);
        var row = due["items"]![0]!;
        Assert.Equal("next_visit", (string)row["timing"]!);
        Assert.Equal("outside", (string)row["destination"]!);
        Assert.NotNull(row["author"] ?? row["orderedBy"] ?? row["physician"]);
        Assert.NotNull(row["orderedOn"] ?? row["serviceDate"] ?? row["orderDate"]);
    }

    [Fact]
    [Trait("Req", "REQ-410-5")]
    public async Task LO6_cancelling_the_next_visit_moves_the_mark_to_the_following_visit_and_cancelling_the_order_or_a_draft_gives_no_mark()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var d28 = await EncounterOnAsync(s, p1, -28);
        var (orderId, version) = await FinalizedLabAsync(s, m, p1, d28);
        var d14 = await EncounterOnAsync(s, p1, -14);
        var d0 = await EncounterOnAsync(s, p1, 0);
        // 間の受診：今の規則（3.2 案 A）では、印は D-14 に出て D0 には出ない。規則を変えたときにこの試験が変わって気づく（15節の2）
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d14));
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d0));

        // 受付を取り消すと、印は次の受付に移る（保存した結び付けがない）
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, d14, p1, "誤って受付")).StatusCode);
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d14));
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d0));

        // 取り消した指示には印が出ない
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(s.Physician, orderId, p1, d28, version)).StatusCode);
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d0));
        Assert.Empty(await DueTestNamesAsync(s.Physician, d0));

        // 下書きには印が出ない（別の患者の受付 d28b で作った下書きでなく、今の患者の下書き）
        var d28c = await EncounterOnAsync(s, p1, -20, s.Diabetes); // 今日に作ってからずらすので、今日の d0 と別の診療科にする（same-day-encounter-exists を避ける）
        var (draft, revision) = await CreateLabOkAsync(s.Physician, d28c, p1);
        await SaveLabOkAsync(s.Physician, draft, LabSaveBody(p1, d28c, revision, "next_visit", "outside", null, LabItem(m, 1, Urine)));
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d0));
    }

    [Fact]
    [Trait("Req", "REQ-410-5")]
    public async Task LO6_same_day_and_date_orders_mark_the_order_encounter_and_the_encounters_on_the_scheduled_day_only()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p1b = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var d28 = await EncounterOnAsync(s, p1, -28);
        var d28Second = await EncounterOnAsync(s, p1, -28, s.Diabetes);
        var today = await EncounterOnAsync(s, p1, 0);
        var otherToday = await EncounterOnAsync(s, p1b, 0);
        var todayDate = await ServiceDateOfAsync(s.Clerk, today);

        await FinalizedLabAsync(s, m, p1, d28, "same_day");
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d28)); // 当日の指示は出した受付そのもの（7.4 は当日を含む）
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d28Second));
        Assert.Equal(0, await LabDueCountAsync(s.Physician, today));
        Assert.Equal(["HbA1c", "空腹時血糖"], await DueTestNamesAsync(s.Physician, d28));

        // 日付の指示：診療日がその日の取消していない受付だけ。間の日の受付や別の患者には出ない
        await FinalizedLabAsync(s, m, p1, d28Second, "date", todayDate, "inside");
        Assert.Equal(1, await LabDueCountAsync(s.Physician, today));
        Assert.Equal(0, await LabDueCountAsync(s.Physician, otherToday));
        Assert.Equal(1, await LabDueCountAsync(s.Physician, d28)); // d28 には上の当日の指示の1件だけ（日付の指示は出ない）
        Assert.Equal(0, await LabDueCountAsync(s.Physician, d28Second)); // 指示を出した受付自身には、日付の指示の印は出ない
    }

    [Fact]
    [Trait("Req", "REQ-410-5")]
    [Trait("Hazard", "HZ-101")]
    public async Task LO7_due_is_read_by_physicians_and_nurses_only_and_a_mark_for_another_patient_is_never_returned_for_this_encounter()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p2 = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var e1 = await EncounterOnAsync(s, p1, -28);
        var e2 = await EncounterOnAsync(s, p2, -28);
        await FinalizedLabAsync(s, m, p1, e1);
        await FinalizedLabAsync(s, m, p2, e2);
        var t1 = await EncounterOnAsync(s, p1, 0);
        var t2 = await EncounterOnAsync(s, p2, 0);

        var (nurse, _) = await StaffOfAsync(s.Tenant, Role.Nurse, 51);
        var (dietitian, _) = await StaffOfAsync(s.Tenant, Role.Dietitian, 52);
        Assert.Equal(HttpStatusCode.OK, (await DueAsync(nurse, t1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DueAsync(s.Physician, t1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DueAsync(s.Clerk, t1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DueAsync(dietitian, t1)).StatusCode);

        // それぞれの受付には、その患者の指示だけが当たる
        var due1 = (await JsonOf(await DueAsync(nurse, t1)))!;
        var due2 = (await JsonOf(await DueAsync(nurse, t2)))!;
        Assert.Equal(p1, (string)due1["patientId"]!);
        Assert.Equal(p2, (string)due2["patientId"]!);
        Assert.Single(due1["items"]!.AsArray());
        Assert.Single(due2["items"]!.AsArray());
        Assert.NotEqual(due1["items"]![0]!["labOrderId"]!.ToString(), due2["items"]![0]!["labOrderId"]!.ToString());
        // 医事職員は受付の読みで数だけを見る
        var encounterText = await (await s.Clerk.GetAsync($"{Enc}/{t1}")).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("HbA1c", encounterText, StringComparison.Ordinal);
        Assert.Equal(1, await LabDueCountAsync(s.Clerk, t1));
        // 読みは患者の閲覧の記録を残す
        Assert.True(await CountAuditAsync(s.Tenant, "patient.viewed", p1) >= 1);
    }
}
