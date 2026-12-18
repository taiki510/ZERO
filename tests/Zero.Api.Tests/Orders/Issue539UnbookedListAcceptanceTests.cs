using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 「目安はあるが予約がない」の一覧（#539 の作る順 NV-c、リスクA）の受入試験。実装より先に qa が書いた。
/// 設計メモ docs/specs/next-visit-guide.md の 12.1 の NV-6〜NV-12・NV-18（6.7 の判定の規則と帰結の表、6.8、7.1、8節）。
/// 要求：REQ-512 の4、REQ-605 の5、REQ-703、HZ-202・HZ-216・HZ-010。帰結の表の行は、それぞれ別の患者で同じ一覧の呼び出しの中に並べて確かめる
/// （1人ずつ一覧を呼ぶと、患者の取り違え（ほかの患者の事実で判定する）が見えないため）。
/// </summary>
public sealed class Issue539UnbookedListAcceptanceTests : Issue539NextVisitTestBase
{
    // ---------- NV-6 ----------

    [Fact]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV6_REQ512_4_a_patient_who_left_without_booking_is_listed_as_not_booked_with_the_guide_and_a_patient_without_guide_is_not()
    {
        var (s, today) = await NvAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, -30);
        await SetGuideOkAsync(s.Physician, e, p, "weeks", intervalCount: 4, memo: "架空のメモ：次回 栄養指導");
        await FinalizedLabAsync(s, m, p, e);
        var none = await PatientAsync(s, 1);
        await EncounterAtAsync(s, none, -30);

        var list = await UnbookedOkAsync(s.Clerk);
        Assert.Equal(D(today), (string)list["serverToday"]!);
        Assert.Equal(Rules, list["condition"]!["rules"]!.AsArray().Select(r => (string)r!).ToArray());
        Assert.Equal("unset", (string)list["condition"]!["settingState"]!);
        Assert.Null(list["condition"]!["overdueAfterDays"]);
        Assert.Equal(1, (int)list["total"]!);
        var row = UnbookedRow(list, p)!;
        Assert.NotNull(row);
        Assert.Null(UnbookedRow(list, none));
        Assert.Equal("not_booked", (string)row["category"]!);
        Assert.Equal(e, (string)row["encounterId"]!);
        Assert.Equal(D(today.AddDays(-30)), (string)row["baseDate"]!);
        Assert.Equal(D(today.AddDays(-2)), (string)row["targetDate"]!);
        Assert.Equal("weeks", (string)row["basis"]!);
        Assert.Equal(4, (int)row["intervalCount"]!);
        Assert.True((bool)row["hasMemo"]!);
        Assert.Equal(2, (int)row["daysPastTarget"]!);
        Assert.False((bool)row["overdue"]!);
        Assert.Null(row["latestCancellation"]);
        Assert.Null(row["latestVisitAfterGuide"]);
        Assert.Equal(1, (int)row["nextVisitLabCount"]!);
        Assert.False(string.IsNullOrEmpty((string?)row["patientNumber"]));
        Assert.Equal("試験　一郎", (string)row["name"]!);

        // メモ・住所・電話番号は返さない。監査は患者IDなしで1件
        var raw = await (await UnbookedAsync(s.Clerk)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("架空のメモ", raw);
        Assert.DoesNotContain("架空県架空市", raw);
        Assert.DoesNotContain("000-9999-0000", raw);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'next_visit_guide.unbooked_list_viewed' AND patient_id IS NULL", ("t", s.Tenant.Id)));

        // 看護師・医師も見られる（appointment.manage.view）
        Assert.Equal(HttpStatusCode.OK, (await UnbookedAsync(s.Physician)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UnbookedAsync((await RoleAsync(s, Role.Nurse, 41)).Browser)).StatusCode);
    }

    // ---------- NV-7 ----------

    [Fact]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV7_HZ202_a_patient_who_cancelled_and_did_not_rebook_is_listed_as_cancelled_with_the_last_cancellation_and_disappears_after_rebooking()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, -10);
        await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(18));
        var first = await SeedBookedAsync(s, p, today.AddDays(18), "09:00");
        var second = await SeedBookedAsync(s, p, today.AddDays(20), "10:00");
        Assert.Null(UnbookedRow(await UnbookedOkAsync(s.Clerk), p)); // 予約がある間は載らない

        await CancelApptOkAsync(s, first, p, "patient_request");
        Assert.Null(UnbookedRow(await UnbookedOkAsync(s.Clerk), p)); // まだ1つ残っている
        await CancelApptOkAsync(s, second, p, "clinic");

        var row = UnbookedRow(await UnbookedOkAsync(s.Clerk), p)!;
        Assert.NotNull(row);
        Assert.Equal("cancelled", (string)row["category"]!);
        var cancellation = row["latestCancellation"]!;
        Assert.Equal(second, (string)cancellation["appointmentId"]!);   // 最後に取り消したもの
        Assert.Equal(D(today.AddDays(20)), (string)cancellation["appointmentDate"]!);
        Assert.Equal("clinic", (string)cancellation["cancelReasonKind"]!);
        Assert.False(string.IsNullOrEmpty((string?)cancellation["cancelledAt"]));

        // 取り直すと載らない
        await SeedBookedAsync(s, p, today.AddDays(25), "09:30");
        Assert.Null(UnbookedRow(await UnbookedOkAsync(s.Clerk), p));
    }

    // ---------- NV-8 ----------

    [Fact]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV8_REQ512_4_noshow_and_an_appointment_restored_by_encounter_cancellation_count_as_booked_but_a_visited_appointment_does_not()
    {
        var (s, today) = await NvAsync();
        var pNoShow = await PatientAsync(s, 0);
        var pRestored = await PatientAsync(s, 1);
        var pVisited = await PatientAsync(s, 2);
        var eNoShow = await EncounterAtAsync(s, pNoShow, -30);
        var eRestored = await EncounterAtAsync(s, pRestored, -30);
        var eVisited = await EncounterAtAsync(s, pVisited, -30);
        foreach (var (e, p) in new[] { (eNoShow, pNoShow), (eRestored, pRestored), (eVisited, pVisited) })
            await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(-2));

        var noShow = await SeedBookedAsync(s, pNoShow, today.AddDays(-2), "09:00");
        await NoShowOkAsync(s, noShow, pNoShow);
        var restored = await SeedBookedAsync(s, pRestored, today, "00:00");
        var restoredEncounter = await ArriveOkAsync(s, pRestored, restored);
        await CancelEncounterOkAsync(s, restoredEncounter, pRestored);
        Assert.Equal("booked", await ApptStatusAsync(restored)); // 予約メモ 6.4：予約済みに戻る
        var visited = await SeedBookedAsync(s, pVisited, today, "00:00");
        await ArriveOkAsync(s, pVisited, visited);

        var list = await UnbookedOkAsync(s.Clerk);
        Assert.Null(UnbookedRow(list, pNoShow));
        Assert.Null(UnbookedRow(list, pRestored));
        var row = UnbookedRow(list, pVisited)!;
        Assert.Equal(Expect("not_booked", eVisited, today.AddDays(-2)), Summary(row));
        Assert.Equal(D(today), (string)row["latestVisitAfterGuide"]!);
        Assert.Null(row["latestCancellation"]);
        Assert.Equal(1, (int)list["total"]!);
    }

    // ---------- NV-9 ----------

    [Fact]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-216")]
    public async Task NV9_HZ216_same_day_appointments_do_not_count_a_preexisting_later_booking_counts_until_visited_and_any_kind_counts()
    {
        var (s, today) = await NvAsync();
        var pSameDay = await PatientAsync(s, 0);
        var pPreexisting = await PatientAsync(s, 1);
        var pVisitedEarly = await PatientAsync(s, 2);
        var pNutrition = await PatientAsync(s, 3);
        var eSameDay = await EncounterAtAsync(s, pSameDay, -20);
        var ePre = await EncounterAtAsync(s, pPreexisting, -20);
        var eEarly = await EncounterAtAsync(s, pVisitedEarly, -20);
        var eNutrition = await EncounterAtAsync(s, pNutrition, -20);

        // 目安の前から入っていた予約（目安の受付の日より後）
        await SeedBookedAsync(s, pPreexisting, today.AddDays(10), "09:00");
        var early = await SeedBookedAsync(s, pVisitedEarly, today, "00:00");
        foreach (var (e, p) in new[] { (eSameDay, pSameDay), (ePre, pPreexisting), (eEarly, pVisitedEarly), (eNutrition, pNutrition) })
            await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(40));
        await SeedBookedAsync(s, pSameDay, today.AddDays(-20), "15:00", "nutrition_guidance"); // 目安の受付と同じ日
        await SeedBookedAsync(s, pNutrition, today.AddDays(30), "10:00", "nutrition_guidance"); // 種類によらず数える

        var before = await UnbookedOkAsync(s.Clerk);
        Assert.Equal(Expect("not_booked", eSameDay, today.AddDays(40)), Summary(UnbookedRow(before, pSameDay)));
        Assert.Null(UnbookedRow(before, pPreexisting));
        Assert.Null(UnbookedRow(before, pVisitedEarly));
        Assert.Null(UnbookedRow(before, pNutrition));

        // 目安の日より前に、前からの予約で来院し（その受診で目安なし）、ほかに数える予約がない
        await ArriveOkAsync(s, pVisitedEarly, early);
        var after = await UnbookedOkAsync(s.Clerk);
        var row = UnbookedRow(after, pVisitedEarly)!;
        Assert.Equal(Expect("not_booked", eEarly, today.AddDays(40)), Summary(row));
        Assert.Equal(D(today), (string)row["latestVisitAfterGuide"]!);
        Assert.Null(UnbookedRow(after, pPreexisting));
    }

    // ---------- NV-10 ----------

    [Fact]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-216")]
    public async Task NV10_the_latest_guide_decides_withdrawn_stops_listing_mixup_falls_back_and_walk_in_visits_do_not_hide_the_patient()
    {
        var (s, today) = await NvAsync();
        var pNew = await PatientAsync(s, 0);
        var pWithdrawn = await PatientAsync(s, 1);
        var pMixup = await PatientAsync(s, 2);
        var pWalkIn = await PatientAsync(s, 3);

        // 新しい受付の目安で判定する（前の受付の目安は使わない）
        var newOld = await EncounterAtAsync(s, pNew, -40);
        var newLatest = await EncounterAtAsync(s, pNew, -10);
        await SetDateGuideOkAsync(s.Physician, newOld, pNew, today.AddDays(-12));
        await SetDateGuideOkAsync(s.Physician, newLatest, pNew, today.AddDays(18));
        // 新しい受付の目安を withdrawn：載らない（前の目安に戻らない）
        var wOld = await EncounterAtAsync(s, pWithdrawn, -40);
        var wLatest = await EncounterAtAsync(s, pWithdrawn, -10);
        await SetDateGuideOkAsync(s.Physician, wOld, pWithdrawn, today.AddDays(-12));
        await SetDateGuideOkAsync(s.Physician, wLatest, pWithdrawn, today.AddDays(18));
        await RemoveGuideOkAsync(s.Physician, wLatest, pWithdrawn, "withdrawn");
        // 新しい受付の目安を mixup：前の受付の目安で判定する
        var xOld = await EncounterAtAsync(s, pMixup, -40);
        var xLatest = await EncounterAtAsync(s, pMixup, -10);
        await SetDateGuideOkAsync(s.Physician, xOld, pMixup, today.AddDays(-12));
        await SetDateGuideOkAsync(s.Physician, xLatest, pMixup, today.AddDays(18));
        await RemoveGuideOkAsync(s.Physician, xLatest, pMixup, "mixup");
        // 目安の後に予約なしで受診し、その受診で目安がない
        var walkGuide = await EncounterAtAsync(s, pWalkIn, -40);
        await SetDateGuideOkAsync(s.Physician, walkGuide, pWalkIn, today.AddDays(-12));
        await EncounterAtAsync(s, pWalkIn, -5);

        var list = await UnbookedOkAsync(s.Clerk);
        Assert.Equal(Expect("not_booked", newLatest, today.AddDays(18)), Summary(UnbookedRow(list, pNew)));
        Assert.Null(UnbookedRow(list, pWithdrawn));
        Assert.Equal(Expect("not_booked", xOld, today.AddDays(-12)), Summary(UnbookedRow(list, pMixup)));
        var walk = UnbookedRow(list, pWalkIn)!;
        Assert.Equal(Expect("not_booked", walkGuide, today.AddDays(-12)), Summary(walk));
        Assert.Equal(D(today.AddDays(-5)), (string)walk["latestVisitAfterGuide"]!);

        // 新しい受付の後の予約だけが数える：前の受付の日より後・新しい受付の日以前の予約は、新しい目安の判定に効かない
        await SeedBookedAsync(s, pNew, today.AddDays(-20), "09:00");
        Assert.Equal(Expect("not_booked", newLatest, today.AddDays(18)), Summary(UnbookedRow(await UnbookedOkAsync(s.Clerk), pNew)));
    }

    [Fact]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV10_on_the_same_day_a_set_guide_beats_withdrawn_even_if_withdrawn_was_recorded_later_two_sets_pick_the_earlier_target_and_all_withdrawn_is_not_listed()
    {
        var (s, today) = await NvAsync();
        var pMixed = await PatientAsync(s, 0);
        var pTwoSets = await PatientAsync(s, 1);
        var pAllWithdrawn = await PatientAsync(s, 2);
        var (other, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);

        // 同じ日の2つの受付：一方「記録」、他方 withdrawn（withdrawn を後に記録）
        var mSet = await EncounterAtAsync(s, pMixed, -10);
        var mWithdrawn = await EncounterAtAsync(s, pMixed, -10, s.Internal);
        await SetDateGuideOkAsync(s.Physician, mSet, pMixed, today.AddDays(30));
        await SetDateGuideOkAsync(other, mWithdrawn, pMixed, today.AddDays(20));
        await RemoveGuideOkAsync(other, mWithdrawn, pMixed, "withdrawn");
        // 同じ日の2つの受付がどちらも「記録」：目安の日の早い方（後に記録した方が早い日）
        var tLate = await EncounterAtAsync(s, pTwoSets, -10);
        var tEarly = await EncounterAtAsync(s, pTwoSets, -10, s.Internal);
        await SetDateGuideOkAsync(s.Physician, tLate, pTwoSets, today.AddDays(40));
        await SetDateGuideOkAsync(other, tEarly, pTwoSets, today.AddDays(25));
        // 同じ日の目安がどちらも withdrawn：前の日の目安に戻らない
        var aOld = await EncounterAtAsync(s, pAllWithdrawn, -40);
        var a1 = await EncounterAtAsync(s, pAllWithdrawn, -10);
        var a2 = await EncounterAtAsync(s, pAllWithdrawn, -10, s.Internal);
        await SetDateGuideOkAsync(s.Physician, aOld, pAllWithdrawn, today.AddDays(-12));
        foreach (var e in new[] { a1, a2 })
        {
            await SetDateGuideOkAsync(s.Physician, e, pAllWithdrawn, today.AddDays(20));
            await RemoveGuideOkAsync(s.Physician, e, pAllWithdrawn, "withdrawn");
        }

        var list = await UnbookedOkAsync(s.Clerk);
        Assert.Equal(Expect("not_booked", mSet, today.AddDays(30)), Summary(UnbookedRow(list, pMixed)));
        Assert.Equal(Expect("not_booked", tEarly, today.AddDays(25)), Summary(UnbookedRow(list, pTwoSets)));
        Assert.Null(UnbookedRow(list, pAllWithdrawn));
    }

    [Fact]
    [Trait("Req", "REQ-512-4")]
    public async Task NV10_recording_a_new_guide_at_a_later_visit_makes_the_new_guide_decide()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var old = await EncounterAtAsync(s, p, -40);
        await SetDateGuideOkAsync(s.Physician, old, p, today.AddDays(-12));
        var appt = await SeedBookedAsync(s, p, today, "00:00");
        var visit = await ArriveOkAsync(s, p, appt);
        Assert.Equal(Expect("not_booked", old, today.AddDays(-12)), Summary(UnbookedRow(await UnbookedOkAsync(s.Clerk), p))); // 予約どおり来て、まだ目安がない
        await SetDateGuideOkAsync(s.Physician, visit, p, today.AddDays(28));
        Assert.Equal(Expect("not_booked", visit, today.AddDays(28)), Summary(UnbookedRow(await UnbookedOkAsync(s.Clerk), p)));
        await RemoveGuideOkAsync(s.Physician, visit, p, "withdrawn"); // 医師が次回を出さない
        Assert.Null(UnbookedRow(await UnbookedOkAsync(s.Clerk), p));
    }

    // ---------- NV-11 ----------

    [Fact]
    [Trait("Req", "REQ-605-5")]
    public async Task NV11_REQ605_5_without_the_setting_nobody_is_overdue_and_with_14_days_the_boundary_is_14_true_13_false_and_overdue_rows_come_first()
    {
        var (s, today) = await NvAsync();
        var p14 = await PatientAsync(s, 0);
        var p13 = await PatientAsync(s, 1);
        var pFuture = await PatientAsync(s, 2);
        var p30 = await PatientAsync(s, 3);
        var e14 = await EncounterAtAsync(s, p14, -60);
        var e13 = await EncounterAtAsync(s, p13, -60);
        var eFuture = await EncounterAtAsync(s, pFuture, -60);
        var e30 = await EncounterAtAsync(s, p30, -60);
        await SetDateGuideOkAsync(s.Physician, eFuture, pFuture, today.AddDays(5));
        await SetDateGuideOkAsync(s.Physician, e13, p13, today.AddDays(-13));
        await SetDateGuideOkAsync(s.Physician, e14, p14, today.AddDays(-14));
        await SetDateGuideOkAsync(s.Physician, e30, p30, today.AddDays(-30));

        var unset = await UnbookedOkAsync(s.Clerk);
        Assert.Equal("unset", (string)unset["condition"]!["settingState"]!);
        Assert.All(RowsOf(unset), r => Assert.False((bool)r!["overdue"]!));
        Assert.Equal(0, (int)unset["overdueCount"]!);
        Assert.Equal(4, (int)unset["total"]!); // 誰も隠さない
        Assert.Equal(new[] { p30, p14, p13, pFuture }, RowsOf(unset).Select(r => (string)r!["patientId"]!).ToArray()); // 目安の日の古い順
        Assert.Equal(-5, (int)UnbookedRow(unset, pFuture)!["daysPastTarget"]!);

        await SetOverdueAsync(s, 14);
        var set = await UnbookedOkAsync(s.Clerk);
        Assert.Equal("set", (string)set["condition"]!["settingState"]!);
        Assert.Equal(14, (int)set["condition"]!["overdueAfterDays"]!);
        Assert.True((bool)UnbookedRow(set, p14)!["overdue"]!);
        Assert.Equal(14, (int)UnbookedRow(set, p14)!["daysPastTarget"]!);
        Assert.False((bool)UnbookedRow(set, p13)!["overdue"]!);
        Assert.Equal(13, (int)UnbookedRow(set, p13)!["daysPastTarget"]!);
        Assert.True((bool)UnbookedRow(set, p30)!["overdue"]!);
        Assert.False((bool)UnbookedRow(set, pFuture)!["overdue"]!);
        Assert.Equal(2, (int)set["overdueCount"]!);
        Assert.Equal(4, (int)set["total"]!);
        Assert.Equal(new[] { p30, p14, p13, pFuture }, RowsOf(set).Select(r => (string)r!["patientId"]!).ToArray());
    }

    [Fact]
    [Trait("Req", "REQ-605-5")]
    public async Task NV11_an_unreadable_setting_still_returns_the_rows_with_setting_state_unreadable_and_no_overdue_mark()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, -60);
        await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(-30));
        await MakeOverdueSettingUnreadableAsync(s);

        var list = await UnbookedOkAsync(s.Clerk);
        Assert.Equal("unreadable", (string)list["condition"]!["settingState"]!);
        Assert.Equal(Expect("not_booked", e, today.AddDays(-30)), Summary(UnbookedRow(list, p)));
        Assert.False((bool)UnbookedRow(list, p)!["overdue"]!);
        Assert.Equal(0, (int)list["overdueCount"]!);
    }

    // ---------- NV-12 ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task NV12_REQ703_the_list_encounter_rows_and_guide_reads_never_show_another_clinics_guides_or_appointments()
    {
        var a = await NvAsync();
        var b = await NvAsync("kakuu-02", "架空第二クリニック");
        var pa = await PatientAsync(a.S, 0);
        var ea = await EncounterAtAsync(a.S, pa, 0);
        await SetDateGuideOkAsync(a.S.Physician, ea, pa, a.Today.AddDays(28));
        var pb = await PatientAsync(b.S, 1);
        var ebOld = await EncounterAtAsync(b.S, pb, -30);
        var eb = await EncounterAtAsync(b.S, pb, 0);
        await SetDateGuideOkAsync(b.S.Physician, ebOld, pb, b.Today.AddDays(-2), "架空のメモ：第二の目安");
        await SetDateGuideOkAsync(b.S.Physician, eb, pb, b.Today.AddDays(28));
        var bAppt = await SeedBookedAsync(b.S, pb, b.Today.AddDays(50), "09:00");
        // B の予約は取り消しておく。予約済みのままだと、基にする目安（ebOld、基準の日 D−30）より後の数える予約になり、
        // pb は B の一覧にも載らない（6.7 の2）。載らない場面では、A の一覧に B の目安・予約が混ざる誤りを見つけられない（PR #887 でテスト担当が直した）
        await CancelApptOkAsync(b.S, bAppt, pb);
        await RemoveGuideOkAsync(b.S.Physician, eb, pb, "mixup");

        var listA = await UnbookedOkAsync(a.S.Clerk);
        Assert.Equal([pa], RowsOf(listA).Select(r => (string)r!["patientId"]!).ToArray());
        var rawA = await (await UnbookedAsync(a.S.Clerk)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(pb, rawA);
        Assert.DoesNotContain(ebOld, rawA);
        Assert.DoesNotContain(bAppt, rawA);
        // B の一覧には、B の目安（mixup を飛ばした ebOld）と B の取り消した予約で pb が載る（A の一覧が空振りでないことの裏付け）
        var listB = await UnbookedOkAsync(b.S.Clerk);
        Assert.Equal([pb], RowsOf(listB).Select(r => (string)r!["patientId"]!).ToArray());
        var rowB = UnbookedRow(listB, pb)!;
        Assert.Equal(Expect("cancelled", ebOld, b.Today.AddDays(-2)), Summary(rowB));
        Assert.Equal(bAppt, (string)rowB["latestCancellation"]!["appointmentId"]!);
        Assert.DoesNotContain(pa, await (await UnbookedAsync(b.S.Clerk)).Content.ReadAsStringAsync(Ct));

        // 受付一覧（A）は B の目安・予約を出さない
        var encountersA = await (await a.S.Clerk.GetAsync(Enc)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(eb, encountersA);
        Assert.DoesNotContain(bAppt, encountersA);

        // A の職員が B の受付の目安を読む・書く：実在しない受付と同じ 404。何も書かない
        var read = await ReadGuideAsync(a.S.Clerk, ebOld, pb);
        var readUnknown = await ReadGuideAsync(a.S.Clerk, Guid.NewGuid().ToString(), pb);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, readUnknown.StatusCode);
        var readRaw = await read.Content.ReadAsStringAsync(Ct);
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(readRaw, await readUnknown.Content.ReadAsStringAsync(Ct)));
        Assert.DoesNotContain("架空のメモ", readRaw);
        var before = await GuideRowsOfPatientAsync(pb);
        Assert.Equal(HttpStatusCode.NotFound, (await PutGuideAsync(a.S.Physician, ebOld, GuideBody(pb, 1, "weeks", intervalCount: 4))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RemoveGuideAsync(a.S.Physician, ebOld, pb, 1, "mixup")).StatusCode);
        Assert.Equal(before, await GuideRowsOfPatientAsync(pb));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task NV12_REQ701_a_dietitian_gets_403_on_the_list_and_on_the_guide_read_and_the_body_has_no_guide()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, -30);
        await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(-2), "架空のメモ：管理栄養士に見せない");
        var (dietitian, _) = await RoleAsync(s, Role.Dietitian, 60);
        var denied = await DenialsAsync(s.Tenant);

        var list = await UnbookedAsync(dietitian);
        var read = await ReadGuideAsync(dietitian, e, p);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        foreach (var raw in new[] { await list.Content.ReadAsStringAsync(Ct), await read.Content.ReadAsStringAsync(Ct) })
        {
            Assert.DoesNotContain(p, raw);
            Assert.DoesNotContain("架空のメモ", raw);
            Assert.DoesNotContain("priorGuide", raw);
        }

        Assert.True(await DenialsAsync(s.Tenant) >= denied + 2);
    }

    // ---------- NV-18 ----------

    /// <summary>
    /// 一覧の行の患者IDと、識別情報・区分・取り消し・目安の組が、その行の患者本人のものか（HZ-010。lessons の受入テストの(8)）。
    /// A と B は患者番号・氏名・カナ・生年月日（と性別）がすべて違い、C は A と同じ読み。A・C は not_booked、B は cancelled。
    /// 目安・予約を作った後に B の氏名と生年月日を訂正して版をずらし、行に今の版の値が出ることを見る。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-010")]
    public async Task NV18_HZ010_every_list_row_carries_its_own_patients_identity_category_cancellation_target_date_and_encounter_even_after_a_correction()
    {
        var (s, today) = await NvAsync();
        static JsonObject Body(string name, string kana, string birth, string sex) => new()
        {
            ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birth, ["sex"] = sex, ["duplicateDecision"] = null,
        };
        var a = await RegisterOkAsync(s.Clerk, Body("試験　花子", "シケン　ハナコ", "1961-03-03", "female"));
        var b = await RegisterOkAsync(s.Clerk, Body("架空　次郎", "カクウ　ジロウ", "1975-07-07", "male"));
        var c = await RegisterOkAsync(s.Clerk, Body("試験　華子", "シケン　ハナコ", "1988-11-21", "female")); // A と同じ読み
        Assert.NotEqual(a.Number, b.Number);

        // 作る順と目安の日の順を食い違わせる（並びの位置で組み合わせると取り違える）
        var eC = await EncounterAtAsync(s, c.Id, -50);
        var eB = await EncounterAtAsync(s, b.Id, -40);
        var eA = await EncounterAtAsync(s, a.Id, -30);
        await SetDateGuideOkAsync(s.Physician, eB, b.Id, today.AddDays(-3));
        await SetDateGuideOkAsync(s.Physician, eA, a.Id, today.AddDays(-20));
        await SetDateGuideOkAsync(s.Physician, eC, c.Id, today.AddDays(10));
        var bAppt = await SeedBookedAsync(s, b.Id, today.AddDays(3), "09:00");
        await CancelApptOkAsync(s, bAppt, b.Id, "patient_request");
        var aAppt = await SeedBookedAsync(s, a.Id, today.AddDays(5), "09:00");
        await CancelApptOkAsync(s, aAppt, a.Id, "clinic");
        await SeedBookedAsync(s, a.Id, today.AddDays(-30), "15:00"); // A の基準の日と同じ日の予約は数えない（A は cancelled のまま）

        var opened = await OpenAsync(s.Clerk, b.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(s.Clerk, b.Id, opened, name: "架空　三郎", nameKana: "カクウ　サブロウ", birthDate: "1975-07-08", reason: "試験：訂正")).StatusCode);

        var expected = new Dictionary<string, (string Number, string Name, string Kana, string Birth, bool SameKana, string Category, string? Cancelled, string? Kind, DateOnly Target, string Encounter)>
        {
            [a.Id] = (a.Number, "試験　花子", "シケン　ハナコ", "1961-03-03", true, "cancelled", aAppt, "clinic", today.AddDays(-20), eA),
            [b.Id] = (b.Number, "架空　三郎", "カクウ　サブロウ", "1975-07-08", false, "cancelled", bAppt, "patient_request", today.AddDays(-3), eB),
            [c.Id] = (c.Number, "試験　華子", "シケン　ハナコ", "1988-11-21", true, "not_booked", null, null, today.AddDays(10), eC),
        };
        var list = await UnbookedOkAsync(s.Clerk);
        Assert.Equal(3, RowsOf(list).Count);
        foreach (var row in RowsOf(list))
        {
            var id = (string)row!["patientId"]!;
            var x = expected[id];
            var where = $"患者 {id} の行";
            Assert.True(x.Number == (string?)row["patientNumber"], $"{where}：患者番号");
            Assert.True(x.Name == (string?)row["name"], $"{where}：氏名（{(string?)row["name"]}）");
            Assert.True(x.Kana == (string?)row["nameKana"], $"{where}：カナ");
            Assert.True(x.Birth == (string?)row["birthDate"], $"{where}：生年月日");
            Assert.True(x.SameKana == (bool)row["hasSameKana"]!, $"{where}：同じ読みの印");
            Assert.True(x.Category == (string?)row["category"], $"{where}：区分");
            Assert.True(D(x.Target) == (string?)row["targetDate"], $"{where}：目安の日");
            Assert.True(x.Encounter == (string?)row["encounterId"], $"{where}：目安の受付");
            Assert.True(x.Cancelled == (string?)row["latestCancellation"]?["appointmentId"], $"{where}：取り消した予約");
            Assert.True(x.Kind == (string?)row["latestCancellation"]?["cancelReasonKind"], $"{where}：取り消しの理由の種類");
        }
    }
}
