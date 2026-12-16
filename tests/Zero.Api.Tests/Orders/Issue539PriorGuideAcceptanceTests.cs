using System.Net;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 目安の読みの「前の目安」（priorGuide・laterGuideBaseDate）と、取り消した受付の目安の扱い（#866）の受入試験（#539 の作る順 NV-c、リスクA）。実装より先に qa が書いた。
/// 設計メモ docs/specs/next-visit-guide.md の 12.1 の NV-20・NV-21・NV-22（3.7、6.4、6.7 の1、7.1 の「前の目安の読み」）。
/// PR #860 の臨床安全の推奨のとおり、NV-20・NV-21 の「出る・出ない」は、実際の値（受付・日・診療科・医師）の比較で書く。
/// PR #873 の推奨のとおり、NV-22 の (f) は同じ一覧の呼び出しの中の2人の結果を両方確かめる。
/// </summary>
public sealed class Issue539PriorGuideAcceptanceTests : Issue539NextVisitTestBase
{
    private const string Doctor = "架空 医師一";

    private static async Task<string> PriorOf(Setup s, string encounterId, string patientId)
    {
        var prior = (await ReadGuideOkAsync(s.Clerk, encounterId, patientId))["priorGuide"]!;
        return (string)prior["kind"]! switch
        {
            "set" => $"set|{(string?)prior["encounterId"]}|{(string?)prior["baseDate"]}|{(string?)prior["targetDate"]}",
            "withdrawn" => $"withdrawn|{(string?)prior["encounterId"]}|{(string?)prior["baseDate"]}",
            var other => other,
        };
    }

    private static string PriorSet(string encounterId, DateOnly baseDate, DateOnly target) => $"set|{encounterId}|{D(baseDate)}|{D(target)}";

    private static string PriorWithdrawn(string encounterId, DateOnly baseDate) => $"withdrawn|{encounterId}|{D(baseDate)}";

    private static async Task<string?> LaterOf(Setup s, string encounterId, string patientId) =>
        (string?)(await ReadGuideOkAsync(s.Clerk, encounterId, patientId))["laterGuideBaseDate"];

    // ---------- NV-20 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV20_a_set_prior_guide_shows_its_encounter_dates_department_acceptance_time_doctor_and_memo_flag_but_not_the_memo()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var old = await EncounterAtAsync(s, p, -40);
        var now = await EncounterAtAsync(s, p, -10, s.Internal);
        await SetGuideOkAsync(s.Physician, old, p, "weeks", intervalCount: 4, memo: "架空のメモ：前の目安のメモ");

        var read = await ReadGuideOkAsync(s.Clerk, now, p);
        var prior = read["priorGuide"]!;
        Assert.Equal("set", (string)prior["kind"]!);
        Assert.Equal(old, (string)prior["encounterId"]!);
        Assert.Equal(D(today.AddDays(-40)), (string)prior["baseDate"]!);
        Assert.Equal(D(today.AddDays(-12)), (string)prior["targetDate"]!);
        Assert.Equal("weeks", (string)prior["basis"]!);
        Assert.Equal(4, (int)prior["intervalCount"]!);
        Assert.Equal("糖尿病内科", (string)prior["departmentName"]!); // 前の受付の診療科（読みを開いた受付は内科）
        Assert.Equal((string)(await EncounterRowAsync(s.Clerk, old))["acceptedAt"]!, (string)prior["acceptedAt"]!);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string)prior["recordedBy"]!["staffId"]!);
        Assert.Equal(Doctor, (string)prior["recordedBy"]!["displayName"]!);
        Assert.True((bool)prior["hasMemo"]!);
        Assert.Null(read["guide"]);
        Assert.Null(read["laterGuideBaseDate"]);
        Assert.DoesNotContain("架空のメモ", await (await ReadGuideAsync(s.Clerk, now, p)).Content.ReadAsStringAsync(Ct));
        // 監査は読みを開いた受付の患者で1件ずつ（前の目安は対象に含めない）
        Assert.Equal(2, await AuditCountAsync(s.Tenant, "next_visit_guide.viewed", p));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV20_prior_guide_is_chosen_like_the_list_mixup_skips_withdrawn_stops_same_day_set_wins_two_sets_take_the_earlier_and_its_own_guide_is_never_used()
    {
        var (s, today) = await NvAsync();
        var (other, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);

        // (b) 直前の日の目安が mixup：その前の日の目安
        var pb = await PatientAsync(s, 1);
        var b0 = await EncounterAtAsync(s, pb, -50);
        var b1 = await EncounterAtAsync(s, pb, -40);
        var bOpen = await EncounterAtAsync(s, pb, -10);
        await SetDateGuideOkAsync(s.Physician, b0, pb, today.AddDays(-20));
        await SetDateGuideOkAsync(s.Physician, b1, pb, today.AddDays(-5));
        await RemoveGuideOkAsync(s.Physician, b1, pb, "mixup");

        // (c) 前の日の目安がすべて withdrawn：withdrawn（それより前の日の「記録」に戻らない）。encounterId は取り除きを後に記録した方
        var pc = await PatientAsync(s, 2);
        var c0 = await EncounterAtAsync(s, pc, -50);
        var c1 = await EncounterAtAsync(s, pc, -40);
        var c2 = await EncounterAtAsync(s, pc, -40, s.Internal);
        var cOpen = await EncounterAtAsync(s, pc, -10);
        await SetDateGuideOkAsync(s.Physician, c0, pc, today.AddDays(-20));
        await SetDateGuideOkAsync(s.Physician, c2, pc, today.AddDays(-5));
        await SetDateGuideOkAsync(s.Physician, c1, pc, today.AddDays(-5));
        await RemoveGuideOkAsync(s.Physician, c1, pc, "withdrawn");
        await RemoveGuideOkAsync(s.Physician, c2, pc, "withdrawn"); // 後に取り除いた

        // (d) 同じ日の別の受付に「記録」と withdrawn（withdrawn を後に記録）：「記録」
        var pd = await PatientAsync(s, 3);
        var dSet = await EncounterAtAsync(s, pd, -10, s.Internal);
        var dWithdrawn = await EncounterAtAsync(s, pd, -10, s.Internal);
        var dOpen = await EncounterAtAsync(s, pd, -10);
        await SetDateGuideOkAsync(s.Physician, dSet, pd, today.AddDays(30));
        await SetDateGuideOkAsync(other, dWithdrawn, pd, today.AddDays(20));
        await RemoveGuideOkAsync(other, dWithdrawn, pd, "withdrawn");

        // (d') 同じ日の別の受付に「記録」が2つ：目安の日の早い方（早い方を先に記録）
        var pe = await PatientAsync(s, 4);
        var eEarly = await EncounterAtAsync(s, pe, -10, s.Internal);
        var eLate = await EncounterAtAsync(s, pe, -10, s.Internal);
        var eOpen = await EncounterAtAsync(s, pe, -10);
        await SetDateGuideOkAsync(s.Physician, eEarly, pe, today.AddDays(25));
        await SetDateGuideOkAsync(other, eLate, pe, today.AddDays(40));

        // (f) 対象がない：mixup だけ・何もない
        var pf = await PatientAsync(s, 5);
        var f0 = await EncounterAtAsync(s, pf, -40);
        var fOpen = await EncounterAtAsync(s, pf, -10);
        await SetDateGuideOkAsync(s.Physician, f0, pf, today.AddDays(-5));
        await RemoveGuideOkAsync(s.Physician, f0, pf, "mixup");
        var pg = await PatientAsync(s, 6);
        var gOpen = await EncounterAtAsync(s, pg, -10);

        Assert.Equal(PriorSet(b0, today.AddDays(-50), today.AddDays(-20)), await PriorOf(s, bOpen, pb));
        Assert.Equal(PriorWithdrawn(c2, today.AddDays(-40)), await PriorOf(s, cOpen, pc));
        Assert.Equal(PriorSet(dSet, today.AddDays(-10), today.AddDays(30)), await PriorOf(s, dOpen, pd));
        Assert.Equal(PriorSet(eEarly, today.AddDays(-10), today.AddDays(25)), await PriorOf(s, eOpen, pe));
        Assert.Equal("none", await PriorOf(s, fOpen, pf));
        Assert.Equal("none", await PriorOf(s, gOpen, pg));

        // (e) 読みを開いた受付の目安自身は、記録でも取り除きでも priorGuide に入らない
        foreach (var (open, p) in new[] { (bOpen, pb), (cOpen, pc), (dOpen, pd), (eOpen, pe), (fOpen, pf), (gOpen, pg) })
            await SetDateGuideOkAsync(s.Physician, open, p, today.AddDays(1));
        Assert.Equal(PriorSet(b0, today.AddDays(-50), today.AddDays(-20)), await PriorOf(s, bOpen, pb));
        Assert.Equal(PriorSet(eEarly, today.AddDays(-10), today.AddDays(25)), await PriorOf(s, eOpen, pe));
        Assert.Equal("none", await PriorOf(s, gOpen, pg));

        // 後の日の目安がない場面では、この受付の目安を mixup で取り除いた後の一覧の基にする目安が priorGuide と一致する
        var opens = new[] { (bOpen, pb), (cOpen, pc), (dOpen, pd), (eOpen, pe), (fOpen, pf), (gOpen, pg) };
        foreach (var (open, p) in opens) await RemoveGuideOkAsync(s.Physician, open, p, "mixup");
        var list = await UnbookedOkAsync(s.Clerk);
        foreach (var (open, p) in opens)
        {
            var prior = (await ReadGuideOkAsync(s.Clerk, open, p))["priorGuide"]!;
            var row = UnbookedRow(list, p);
            if ((string)prior["kind"]! == "set")
            {
                Assert.True(row is not null, $"priorGuide は set なのに一覧に載らない（受付 {open}）");
                Assert.Equal((string)prior["encounterId"]!, (string)row!["encounterId"]!);
                Assert.Equal((string)prior["targetDate"]!, (string)row["targetDate"]!);
            }
            else
            {
                Assert.True(row is null, $"priorGuide は {(string)prior["kind"]!} なのに一覧に載る（受付 {open}）");
            }
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    public async Task NV20_later_guide_base_date_is_the_newest_later_day_with_a_set_or_withdrawn_guide_ignoring_mixup_and_the_same_day()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var open = await EncounterAtAsync(s, p, -40);
        var sameDay = await EncounterAtAsync(s, p, -40, s.Internal);
        var setLater = await EncounterAtAsync(s, p, -20);
        var withdrawnLater = await EncounterAtAsync(s, p, -10);
        var mixupLatest = await EncounterAtAsync(s, p, -5);
        await SetDateGuideOkAsync(s.Physician, sameDay, p, today.AddDays(10));
        Assert.Null(await LaterOf(s, open, p)); // 同じ日の別の受付は数えない
        await SetDateGuideOkAsync(s.Physician, setLater, p, today.AddDays(10));
        Assert.Equal(D(today.AddDays(-20)), await LaterOf(s, open, p));
        await SetDateGuideOkAsync(s.Physician, withdrawnLater, p, today.AddDays(10));
        await RemoveGuideOkAsync(s.Physician, withdrawnLater, p, "withdrawn");
        await SetDateGuideOkAsync(s.Physician, mixupLatest, p, today.AddDays(10));
        await RemoveGuideOkAsync(s.Physician, mixupLatest, p, "mixup");
        Assert.Equal(D(today.AddDays(-10)), await LaterOf(s, open, p));
        Assert.Equal(D(today.AddDays(-10)), await LaterOf(s, setLater, p));
        Assert.Null(await LaterOf(s, withdrawnLater, p));
    }

    // ---------- NV-21 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-010")]
    [Trait("Hazard", "HZ-001")]
    public async Task NV21_HZ010_prior_and_later_guides_come_only_from_the_encounters_own_patient_not_from_other_patients_or_another_clinic()
    {
        var (s, today) = await NvAsync();
        var p = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var sameReading = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var different = await PatientAsync(s, 3);
        var pOld = await EncounterAtAsync(s, p, -40);
        var pOpen = await EncounterAtAsync(s, p, -10);
        await SetDateGuideOkAsync(s.Physician, pOld, p, today.AddDays(-12));

        // ほかの患者に、より新しい日・同じ日の「記録」と withdrawn
        foreach (var q in new[] { sameReading, different })
        {
            var qSameDaySet = await EncounterAtAsync(s, q, -10, s.Internal);
            var qSameDayWithdrawn = await EncounterAtAsync(s, q, -10);
            var qLater = await EncounterAtAsync(s, q, -5);
            var qLaterWithdrawn = await EncounterAtAsync(s, q, -3);
            await SetDateGuideOkAsync(s.Physician, qSameDaySet, q, today.AddDays(9));
            await SetDateGuideOkAsync(s.Physician, qSameDayWithdrawn, q, today.AddDays(8));
            await RemoveGuideOkAsync(s.Physician, qSameDayWithdrawn, q, "withdrawn");
            await SetDateGuideOkAsync(s.Physician, qLater, q, today.AddDays(7));
            await SetDateGuideOkAsync(s.Physician, qLaterWithdrawn, q, today.AddDays(6));
            await RemoveGuideOkAsync(s.Physician, qLaterWithdrawn, q, "withdrawn");
        }

        // 別の医療機関に同じ形
        var b = await NvAsync("kakuu-02", "架空第二クリニック");
        var pb = (await RegisterOkAsync(b.S.Clerk, Person(1))).Id;
        var bSame = await EncounterAtAsync(b.S, pb, -10);
        var bLater = await EncounterAtAsync(b.S, pb, -5);
        await SetDateGuideOkAsync(b.S.Physician, bSame, pb, b.Today.AddDays(9));
        await SetDateGuideOkAsync(b.S.Physician, bLater, pb, b.Today.AddDays(7));

        Assert.Equal(PriorSet(pOld, today.AddDays(-40), today.AddDays(-12)), await PriorOf(s, pOpen, p));
        Assert.Null(await LaterOf(s, pOpen, p));
        Assert.Null(await LaterOf(s, pOld, p)); // ほかの患者の後の日の目安は数えない（P の後の受付 pOpen には目安がない）
        await SetDateGuideOkAsync(s.Physician, pOpen, p, today.AddDays(20));
        Assert.Equal(D(today.AddDays(-10)), await LaterOf(s, pOld, p)); // P 自身の後の目安なら出る（空振りでないことの確かめ）
        Assert.Equal(PriorSet(pOld, today.AddDays(-40), today.AddDays(-12)), await PriorOf(s, pOpen, p));
        Assert.Equal(Expect("not_booked", pOpen, today.AddDays(20)), Summary(UnbookedRow(await UnbookedOkAsync(s.Clerk), p)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-001")]
    public async Task NV21_the_409_404_and_403_responses_of_the_guide_read_carry_no_prior_or_later_guide_dates_department_or_doctor()
    {
        var (s, today) = await NvAsync();
        var p = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var sameReading = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var pOld = await EncounterAtAsync(s, p, -40);
        var pOpen = await EncounterAtAsync(s, p, -10, s.Internal);
        var pLater = await EncounterAtAsync(s, p, -3);
        await SetDateGuideOkAsync(s.Physician, pOld, p, today.AddDays(-12), "架空のメモ：前の目安");
        await SetDateGuideOkAsync(s.Physician, pLater, p, today.AddDays(25));
        var (dietitian, _) = await RoleAsync(s, Role.Dietitian, 60);

        var mismatch = await ReadGuideAsync(s.Clerk, pOpen, sameReading);
        var unknown = await ReadGuideAsync(s.Clerk, Guid.NewGuid().ToString(), p);
        var forbidden = await ReadGuideAsync(dietitian, pOpen, p);
        await AssertProblemAsync(mismatch, HttpStatusCode.Conflict, "next-visit-guide-context-mismatch");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        foreach (var (what, response) in new[] { ("409", mismatch), ("404", unknown), ("403", forbidden) })
        {
            var raw = await response.Content.ReadAsStringAsync(Ct);
            foreach (var leak in new[] { "priorGuide", "laterGuideBaseDate", pOld, pLater, D(today.AddDays(-40)), D(today.AddDays(-12)), D(today.AddDays(-3)), "糖尿病内科", Doctor, "架空のメモ" })
                Assert.False(raw.Contains(leak, StringComparison.Ordinal), $"{what} の本文に {leak} が出ている");
        }
    }

    // ---------- NV-22 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV22_HZ202_a_withdrawn_or_mixup_guide_on_a_cancelled_encounter_stops_deciding_and_the_previous_guide_lists_the_patient_again()
    {
        var (s, today) = await NvAsync();
        // (a) withdrawn → 取消、(b) mixup → 取消、(c) 前の受付に目安なし
        var pa = await PatientAsync(s, 0);
        var pb = await PatientAsync(s, 1);
        var pc = await PatientAsync(s, 2);
        var a0 = await EncounterAtAsync(s, pa, -30);
        var a7 = await EncounterAtAsync(s, pa, -23);
        var b0 = await EncounterAtAsync(s, pb, -30);
        var b7 = await EncounterAtAsync(s, pb, -23);
        await EncounterAtAsync(s, pc, -30);
        var c7 = await EncounterAtAsync(s, pc, -23);
        await SetDateGuideOkAsync(s.Physician, a0, pa, today.AddDays(-2));
        await SetDateGuideOkAsync(s.Physician, b0, pb, today.AddDays(-2));
        foreach (var (e, p) in new[] { (a7, pa), (b7, pb), (c7, pc) }) await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(5));
        await RemoveGuideOkAsync(s.Physician, a7, pa, "withdrawn"); // 取り違えの目安の理由を選び誤った
        await RemoveGuideOkAsync(s.Physician, b7, pb, "mixup");
        await RemoveGuideOkAsync(s.Physician, c7, pc, "withdrawn");

        var before = await UnbookedOkAsync(s.Clerk);
        Assert.Null(UnbookedRow(before, pa)); // 取消の前は載らない
        Assert.Equal(Expect("not_booked", b0, today.AddDays(-2)), Summary(UnbookedRow(before, pb)));
        Assert.Null(UnbookedRow(before, pc));

        foreach (var (e, p) in new[] { (a7, pa), (b7, pb), (c7, pc) }) await CancelEncounterOkAsync(s, e, p);
        var after = await UnbookedOkAsync(s.Clerk);
        Assert.Equal(Expect("not_booked", a0, today.AddDays(-2)), Summary(UnbookedRow(after, pa))); // 取り違えたまま消えたままにならない
        Assert.Equal(Expect("not_booked", b0, today.AddDays(-2)), Summary(UnbookedRow(after, pb)));
        Assert.Null(UnbookedRow(after, pc));

        // 取り消した受付の目安の読みは、取り除きの版をそのまま返す
        Assert.Equal("withdrawn", (string)(await ReadGuideOkAsync(s.Clerk, a7, pa))["guide"]!["removalCause"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV22_d_same_day_two_withdrawn_guides_stay_unlisted_when_one_encounter_is_cancelled_and_fall_back_when_both_are()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e0 = await EncounterAtAsync(s, p, -30);
        var w1 = await EncounterAtAsync(s, p, -23);
        var w2 = await EncounterAtAsync(s, p, -23, s.Internal);
        await SetDateGuideOkAsync(s.Physician, e0, p, today.AddDays(-2));
        foreach (var e in new[] { w1, w2 })
        {
            await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(5));
            await RemoveGuideOkAsync(s.Physician, e, p, "withdrawn");
        }

        Assert.Null(UnbookedRow(await UnbookedOkAsync(s.Clerk), p));
        await CancelEncounterOkAsync(s, w1, p);
        Assert.Null(UnbookedRow(await UnbookedOkAsync(s.Clerk), p)); // 取り消していない方の withdrawn で、その日はすべて取り除き
        await CancelEncounterOkAsync(s, w2, p);
        Assert.Equal(Expect("not_booked", e0, today.AddDays(-2)), Summary(UnbookedRow(await UnbookedOkAsync(s.Clerk), p)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV22_e_the_guide_read_drops_a_cancelled_encounters_withdrawn_guide_from_later_guide_base_date_and_prior_guide()
    {
        var (s, today) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var d0 = await EncounterAtAsync(s, p, -30);
        var mid = await EncounterAtAsync(s, p, -26);
        var d7 = await EncounterAtAsync(s, p, -23);
        var after = await EncounterAtAsync(s, p, -10);
        await SetDateGuideOkAsync(s.Physician, d0, p, today.AddDays(-2));
        await SetDateGuideOkAsync(s.Physician, d7, p, today.AddDays(5));
        await RemoveGuideOkAsync(s.Physician, d7, p, "withdrawn");

        Assert.Equal(D(today.AddDays(-23)), await LaterOf(s, mid, p));
        Assert.Equal(PriorWithdrawn(d7, today.AddDays(-23)), await PriorOf(s, after, p)); // 取消の前

        await CancelEncounterOkAsync(s, d7, p);
        Assert.Null(await LaterOf(s, mid, p));
        Assert.Equal(PriorSet(d0, today.AddDays(-30), today.AddDays(-2)), await PriorOf(s, after, p));
        Assert.Null(await LaterOf(s, d0, p)); // 後の日の目安は取り消した受付のものだけ
    }

    /// <summary>
    /// (f) 同じ一覧の呼び出しの中の2人：X は取り消していない受付の withdrawn で載らず、Y は取り消した受付の withdrawn で前の目安に戻って載る。
    /// X の withdrawn の受付と同じ日に、同じ医療機関の別の患者 Z と、別の医療機関の患者 W の受付を withdrawn にして取り消す。
    /// 取消の読みの結果を目安の行に組み合わせるときに受付の ID を鍵にしていなければ（日や患者で組む、並びの位置で組む）、X か Y の答えが変わる。
    /// </summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV22_f_in_one_list_call_X_with_a_live_withdrawn_stays_unlisted_and_Y_with_a_cancelled_withdrawn_is_listed_regardless_of_others_cancellations()
    {
        var (s, today) = await NvAsync();
        var b = await NvAsync("kakuu-02", "架空第二クリニック");
        var x = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var y = (await RegisterOkAsync(s.Clerk, Person(2))).Id; // X と同じ読み
        var z = await PatientAsync(s, 3);
        var w = (await RegisterOkAsync(b.S.Clerk, Person(1))).Id;

        var x0 = await EncounterAtAsync(s, x, -30);
        var x7 = await EncounterAtAsync(s, x, -23);
        var y0 = await EncounterAtAsync(s, y, -30);
        var y7 = await EncounterAtAsync(s, y, -23);
        var z7 = await EncounterAtAsync(s, z, -23);
        var w7 = await EncounterAtAsync(b.S, w, -23);
        await SetDateGuideOkAsync(s.Physician, x0, x, today.AddDays(-2));
        await SetDateGuideOkAsync(s.Physician, y0, y, today.AddDays(-3));
        foreach (var (e, p) in new[] { (x7, x), (y7, y), (z7, z) })
        {
            await SetDateGuideOkAsync(s.Physician, e, p, today.AddDays(5));
            await RemoveGuideOkAsync(s.Physician, e, p, "withdrawn");
        }

        await SetDateGuideOkAsync(b.S.Physician, w7, w, b.Today.AddDays(5));
        await RemoveGuideOkAsync(b.S.Physician, w7, w, "withdrawn");
        await CancelEncounterOkAsync(s, y7, y);
        await CancelEncounterOkAsync(s, z7, z);
        await CancelEncounterOkAsync(b.S, w7, w);

        var list = await UnbookedOkAsync(s.Clerk);
        Assert.Null(UnbookedRow(list, x));
        Assert.Equal(Expect("not_booked", y0, today.AddDays(-3)), Summary(UnbookedRow(list, y)));
        Assert.Null(UnbookedRow(list, z));
        Assert.Equal(1, (int)list["total"]!);
        Assert.Equal(PriorWithdrawn(x7, today.AddDays(-23)), await PriorOf(s, await EncounterAtAsync(s, x, -10), x));
    }
}
