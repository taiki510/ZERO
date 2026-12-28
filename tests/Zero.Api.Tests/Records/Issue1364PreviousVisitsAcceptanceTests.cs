using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 前の受診の読みの口が返す中身（#1364、リスクA）：どの患者の・どの受診の・どの版か、取消・下書き・後の受診の扱い。前提と名前は <see cref="Issue1364TestBase"/>。
/// 件数の切り方と続きは <see cref="Issue1364PagingAcceptanceTests"/>、権限と閲覧の記録は <see cref="Issue1364AccessAcceptanceTests"/>。
/// </summary>
[Trait("Issue", "1364")]
[Trait("Status", "Pending")]
public sealed class Issue1364PreviousVisitsAcceptanceTests : Issue1364TestBase
{
    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-302-5")]
    public async Task PV1_a_previous_prescription_corrected_today_stays_under_the_day_of_its_own_visit_and_today_appears_only_as_the_finalized_time()
    {
        var (s, m, p) = await OnePatientAsync();
        var previous = await VisitAsync(s, p, diabetes: true);
        var soap = await SoapAsync(s.Physician, p, previous);
        var (rx, v1) = await FinalizedRxAsync(s, m, p, previous, "1.5");
        await AgeAsync(s.Tenant, 28);
        var today = await VisitAsync(s, p);
        var v2 = await CorrectOkAsync(s, m, rx, p, previous, v1, "3");
        var before = DateTimeOffset.UtcNow.AddMinutes(-5);

        var (raw, json) = await PreviousRawAsync(s.Physician, today, p);

        Assert.Equal(await DayAsync(), (string)json["serviceDate"]!);
        Assert.True((bool)json["serviceDateIsToday"]!);
        Assert.InRange(json["readAt"]!.GetValue<DateTimeOffset>(), before, DateTimeOffset.UtcNow.AddMinutes(5));
        var day = await DayAsync(28);
        AssertPrevious(json, "visit", day, previous);
        AssertPrevious(json, "records", day, previous);
        AssertPrevious(json, "prescriptions", day, previous);
        Assert.Equal([previous], VisitIds(json));
        var visit = VisitOf(json, previous);
        AssertVisitFacts(await GetEncounterAsync(s.Clerk, previous), visit); // 診療日・受付の時刻・診療科・担当・来院の種類は、受付の値
        Assert.Equal(day, (string)visit["serviceDate"]!);

        var row = Assert.Single(Arr(visit, "prescriptions"));
        Assert.Equal(rx, (string)row["prescriptionId"]!);
        Assert.Equal(previous, (string)row["encounterId"]!);
        Assert.Equal(p, (string)row["patientId"]!);
        Assert.Equal(v2, (string)row["versionId"]!);
        Assert.Equal(2, (int)row["versionNumber"]!);
        Assert.Equal(await DayAsync(), TokyoDay(row["finalizedAt"]!.GetValue<DateTimeOffset>())); // 訂正した日は確定の日時にだけ出る
        Assert.Equal("架空 医師一", (string)row["finalizedBy"]!["displayName"]!);
        Assert.Equal("架空 医師一", (string)row["author"]!["displayName"]!);
        Assert.Equal(3m, Dec(row["lines"]![0]!["dose"]!["amount"]));
        Assert.False(row.AsObject().ContainsKey("clinicalAt"), "処方の行に clinicalAt（確定の日時）があると、受診の日と取り違える（7.2）");

        var record = Assert.Single(Arr(visit, "records"));
        Assert.Equal(soap.RecordId, (string)record["recordId"]!);
        Assert.Equal(soap.VersionId, (string)record["versionId"]!);
        Assert.Equal(p, (string)record["patientId"]!);
        Assert.Equal(previous, (string)record["encounterId"]!);
        Assert.Equal(day, TokyoDay(record["finalizedAt"]!.GetValue<DateTimeOffset>()));
        Assert.Equal("架空 医師一", (string)record["author"]!["displayName"]!);
        Assert.Equal("架空 医師一", (string)record["finalizedBy"]!["displayName"]!);
        Assert.Equal(("架空の訴え", "架空の所見", "架空の評価", PlanMark),
            ((string)record["subjective"]!, (string)record["objective"]!, (string)record["assessment"]!, (string)record["plan"]!));
        Assert.Contains(PlanMark, raw, StringComparison.Ordinal);
        AssertNothingHidden(visit);
        Assert.Empty(Arr(json, "omittedItemTypes"));
        Assert.Null(json["nextBefore"]);
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-006")]
    public async Task PV2_only_visits_before_the_opened_one_are_returned_and_same_day_later_future_and_cancelled_visits_are_not()
    {
        var (s, _, p) = await OnePatientAsync();
        var oldest = await VisitAsync(s, p);
        await SoapAsync(s.Physician, p, oldest, "最も古い受診の計画");
        await AgeAsync(s.Tenant, 14);
        var cancelled = await VisitAsync(s, p); // いちばん新しい前の受付は取消
        await CancelVisitAsync(s, cancelled, p);
        await AgeAsync(s.Tenant, 14);
        var morning = await VisitAsync(s, p);
        await SoapAsync(s.Physician, p, morning, "先の受付の計画");
        var later = await VisitAsync(s, p, diabetes: true);
        await SoapAsync(s.Physician, p, later, "後の受付の計画");
        var oldestDay = await DayAsync(28);

        // 今日の先の受付：前の受診だけ。後の受付は、あることだけ
        var (raw, json) = await PreviousRawAsync(s.Physician, morning, p);
        Assert.Equal([oldest], VisitIds(json));
        AssertPrevious(json, "visit", oldestDay, oldest); // 取消した受付は「前回」にならない
        Assert.True((bool)json["hasLaterVisits"]!);
        Assert.DoesNotContain("後の受付の計画", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("先の受付の計画", raw, StringComparison.Ordinal); // 今書いている受付のものも出ない
        Assert.DoesNotContain(later, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(cancelled, raw, StringComparison.Ordinal);

        // 今日の後の受付：先の受付は「前の受診」に入るが、「前回」は前の日のまま
        (raw, json) = await PreviousRawAsync(s.Physician, later, p);
        Assert.Equal([morning, oldest], VisitIds(json));
        Assert.Equal(await DayAsync(), (string)VisitOf(json, morning)["serviceDate"]!);
        AssertPrevious(json, "visit", oldestDay, oldest);
        AssertPrevious(json, "records", oldestDay, oldest);
        Assert.False((bool)json["hasLaterVisits"]!);
        Assert.DoesNotContain("後の受付の計画", raw, StringComparison.Ordinal);

        // 前の日の受付を開いた：その後の受診は出ない
        (raw, json) = await PreviousRawAsync(s.Physician, oldest, p);
        Assert.Empty(VisitIds(json));
        Assert.Equal(oldestDay, (string)json["serviceDate"]!);
        Assert.False((bool)json["serviceDateIsToday"]!);
        Assert.True((bool)json["hasLaterVisits"]!);
        AssertPrevious(json, "visit", null);
        AssertPrevious(json, "records", null);
        AssertPrevious(json, "prescriptions", null);
        Assert.DoesNotContain("受付の計画", raw, StringComparison.Ordinal);

        // 取消した受付からも読める（順は受付の値で決まる。7.3）
        Assert.Equal([oldest], VisitIds(await PreviousOkAsync(s.Physician, cancelled, p)));
    }

    [Fact]
    [Trait("Req", "REQ-302-3")]
    [Trait("Req", "REQ-302-4")]
    [Trait("Req", "REQ-323-2")]
    [Trait("Hazard", "HZ-121")]
    [Trait("Hazard", "HZ-122")]
    [Trait("Hazard", "HZ-139")]
    public async Task PV4_cancelled_draft_and_superseded_contents_are_nowhere_in_the_response_only_their_counts_and_authors()
    {
        var (s, m, p) = await OnePatientAsync();
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        // 前回の日の2つの受付。内科：訂正した記録・処方と、ほかの医師の下書き。糖尿病内科：取消した記録・処方と、自分の下書き、やめた下書き
        var kept = await VisitAsync(s, p);
        var dropped = await VisitAsync(s, p, diabetes: true);
        var soap = await SoapAsync(s.Physician, p, kept, "訂正前計画の目印");
        soap = await CorrectSoapAsync(s.Physician, soap, "訂正後計画の目印");
        var (rx, rxRevision) = await RxDraftAsync(s.Physician, m, p, kept, "訂正前補足の目印");
        var rxV1 = await FinalizeRxOkAsync(s.Physician, rx, p, kept, rxRevision);
        var rxV2 = await CorrectOkAsync(s, m, rx, p, kept, rxV1, "3", "処方訂正理由の目印");
        await SoapDraftAsync(second, p, kept, "他人下書計画の目印");
        await RxDraftAsync(second, m, p, kept, "他人下書補足の目印");

        var voided = await SoapAsync(s.Physician, p, dropped, "取消記録計画の目印");
        await VoidRecordAsync(s.Physician, voided, "記録取消理由の目印");
        var (cancelledRx, cancelledRevision) = await RxDraftAsync(s.Physician, m, p, dropped, "取消処方補足の目印");
        var cancelledVersion = await FinalizeRxOkAsync(s.Physician, cancelledRx, p, dropped, cancelledRevision);
        await OkAsync(CancelRxAsync(s.Physician, cancelledRx, p, dropped, cancelledVersion, reason: "処方取消理由の目印"));
        var (discardedRx, discardedRevision) = await RxDraftAsync(s.Physician, m, p, dropped, "破棄補足の目印");
        await OkAsync(DiscardRxAsync(s.Physician, discardedRx, p, dropped, discardedRevision));
        await SoapDraftAsync(s.Physician, p, dropped, "自分下書計画の目印");
        await RxDraftAsync(s.Physician, m, p, dropped, "自分下書補足の目印");
        await AgeAsync(s.Tenant, 28);
        var today = await VisitAsync(s, p);

        var (raw, json) = await PreviousRawAsync(s.Physician, today, p);

        Assert.Contains("訂正後計画の目印", raw, StringComparison.Ordinal); // 今の版だけが出る
        foreach (var hidden in new[]
                 {
                     "訂正前計画", "訂正前補足", "処方訂正理由", "他人下書計画", "他人下書補足", "取消記録計画", "記録取消理由", "取消処方補足", "処方取消理由",
                     "破棄補足", "自分下書計画", "自分下書補足", "計画の書き誤り", voided.RecordId, voided.VersionId, cancelledRx, cancelledVersion, discardedRx, rxV1,
                 })
        {
            Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal);
        }

        var visit = VisitOf(json, kept);
        Assert.Equal((soap.RecordId, soap.VersionId, 2), ((string)Arr(visit, "records").Single()["recordId"]!, (string)visit["records"]![0]!["versionId"]!, (int)visit["records"]![0]!["versionNumber"]!));
        Assert.Equal((rx, rxV2), ((string)Arr(visit, "prescriptions").Single()["prescriptionId"]!, (string)visit["prescriptions"]![0]!["versionId"]!));
        Assert.Equal((0, 0), ((int)visit["voidedRecordCount"]!, (int)visit["cancelledPrescriptionCount"]!));
        AssertDraftRow(Assert.Single(Arr(visit, "recordDrafts")), "架空 医師二", mine: false);
        AssertDraftRow(Assert.Single(Arr(visit, "prescriptionDrafts")), "架空 医師二", mine: false);

        visit = VisitOf(json, dropped);
        Assert.Empty(RecordIds(visit));
        Assert.Empty(RxIds(visit));
        Assert.Equal((1, 1), ((int)visit["voidedRecordCount"]!, (int)visit["cancelledPrescriptionCount"]!)); // やめた下書きは数えない
        AssertDraftRow(Assert.Single(Arr(visit, "recordDrafts")), "架空 医師一", mine: true);
        AssertDraftRow(Assert.Single(Arr(visit, "prescriptionDrafts")), "架空 医師一", mine: true);

        // 読む人が替わると、自分のものかの印だけが替わる（中身はどちらにも出ない）
        (raw, json) = await PreviousRawAsync(second, today, p);
        AssertDraftRow(Assert.Single(Arr(VisitOf(json, kept), "recordDrafts")), "架空 医師二", mine: true);
        AssertDraftRow(Assert.Single(Arr(VisitOf(json, dropped), "prescriptionDrafts")), "架空 医師一", mine: false);
        Assert.DoesNotContain("下書計画", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("下書補足", raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-302-5")]
    public async Task PV12_the_previous_visit_day_is_the_same_as_the_one_reception_decides_for_none_one_two_on_a_day_and_a_cancelled_newest()
    {
        var (s, _, p) = await OnePatientAsync();

        async Task CheckAsync(string encounterId, string? expectedDay, params string[] expected)
        {
            var json = await PreviousOkAsync(s.Physician, encounterId, p);
            AssertPrevious(json, "visit", expectedDay, expected);
            // 前の受付がないときの Reception の口は、今は null でなく 0001-01-01 を返す（ReceptionTypes.cs の約束と違う既存の誤り。#1364 の PR に記載）ので、ここでは比べない
            if (expectedDay is not null) Assert.Equal(expectedDay, await PreviousServiceDateAsync(s.Tenant, encounterId));
        }

        var first = await VisitAsync(s, p);
        await CheckAsync(first, null);
        await AgeAsync(s.Tenant, 10);
        var a = await VisitAsync(s, p);
        await CheckAsync(a, await DayAsync(10), first);
        var b = await VisitAsync(s, p, diabetes: true);
        await CheckAsync(b, await DayAsync(10), first); // 同じ日の先の受付は「前回」ではない
        await AgeAsync(s.Tenant, 10);
        var c = await VisitAsync(s, p);
        await CheckAsync(c, await DayAsync(10), a, b); // 前回の日の受付は両方
        await CancelVisitAsync(s, c, p);
        await AgeAsync(s.Tenant, 10);
        var today = await VisitAsync(s, p);
        await CheckAsync(today, await DayAsync(20), a, b); // いちばん新しい前の受付は取消
    }

    private async Task<string?> PreviousServiceDateAsync(TestTenant tenant, string encounterId)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            var day = await scope.ServiceProvider.GetRequiredService<IEncounterDirectory>().GetPreviousServiceDateAsync(EncounterId.From(Guid.Parse(encounterId)), Ct);
            return day is { } d ? Iso(d) : null;
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    [Fact]
    [Trait("Req", "REQ-302-5")]
    public async Task PV13_both_visits_of_the_previous_day_are_pointed_to_and_the_side_without_a_finalized_one_keeps_its_cancelled_count_and_draft_author()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        async Task<(string P, string Internal, string Diabetes)> TwoVisitsAsync(int person)
        {
            var p = (await RegisterOkAsync(s.Clerk, Person(person))).Id;
            return (p, await VisitAsync(s, p), await VisitAsync(s, p, diabetes: true));
        }

        // (1) 両方に処方と記録　(2) 片方だけに処方・もう片方だけに記録　(3) 片方は確定、もう片方は取消だけ　(4) 片方は確定、もう片方は下書きだけ
        var both = await TwoVisitsAsync(1);
        var split = await TwoVisitsAsync(2);
        var cancelled = await TwoVisitsAsync(3);
        var draft = await TwoVisitsAsync(4);
        foreach (var (p, e) in new[] { (both.P, both.Internal), (both.P, both.Diabetes), (split.P, split.Internal), (cancelled.P, cancelled.Internal), (draft.P, draft.Internal) })
            await FinalizedRxAsync(s, m, p, e);
        foreach (var (p, e) in new[] { (both.P, both.Internal), (both.P, both.Diabetes), (split.P, split.Diabetes), (cancelled.P, cancelled.Internal), (draft.P, draft.Internal) })
            await SoapAsync(s.Physician, p, e);
        var (rx, v) = await FinalizedRxAsync(s, m, cancelled.P, cancelled.Diabetes);
        await CancelRxOkAsync(s.Physician, rx, cancelled.P, cancelled.Diabetes, v);
        await VoidRecordAsync(s.Physician, await SoapAsync(s.Physician, cancelled.P, cancelled.Diabetes));
        await RxDraftAsync(second, m, draft.P, draft.Diabetes);
        await SoapDraftAsync(second, draft.P, draft.Diabetes, "架空の下書きの計画");
        await AgeAsync(s.Tenant, 14);
        var day = await DayAsync(14);

        async Task<JsonNode> ReadAsync((string P, string Internal, string Diabetes) c, string[] records, string[] prescriptions)
        {
            var json = await PreviousOkAsync(s.Physician, await VisitAsync(s, c.P), c.P);
            AssertPrevious(json, "visit", day, c.Internal, c.Diabetes);
            AssertPrevious(json, "records", day, records);
            AssertPrevious(json, "prescriptions", day, prescriptions);
            Assert.Equal((0, 0), (Skipped(json, "records"), Skipped(json, "prescriptions"))); // 前回の日のものは、その受付の行で分かる（7.4）
            Assert.Equal([c.Diabetes, c.Internal], VisitIds(json)); // 前回の日の受付は、確定したものがなくても両方ある
            return json;
        }

        var json1 = await ReadAsync(both, [both.Internal, both.Diabetes], [both.Internal, both.Diabetes]);
        Assert.All(Arr(json1, "visits"), visit => Assert.Equal((1, 1), (RecordIds(visit).Length, RxIds(visit).Length)));

        var json2 = await ReadAsync(split, [split.Diabetes], [split.Internal]);
        Assert.Equal((0, 1), (RecordIds(VisitOf(json2, split.Internal)).Length, RxIds(VisitOf(json2, split.Internal)).Length));
        Assert.Equal((1, 0), (RecordIds(VisitOf(json2, split.Diabetes)).Length, RxIds(VisitOf(json2, split.Diabetes)).Length));

        var json3 = VisitOf(await ReadAsync(cancelled, [cancelled.Internal], [cancelled.Internal]), cancelled.Diabetes);
        Assert.Equal((0, 0), (RecordIds(json3).Length, RxIds(json3).Length));
        Assert.Equal((1, 1), ((int)json3["voidedRecordCount"]!, (int)json3["cancelledPrescriptionCount"]!));

        var json4 = VisitOf(await ReadAsync(draft, [draft.Internal], [draft.Internal]), draft.Diabetes);
        Assert.Equal((0, 0), ((int)json4["voidedRecordCount"]!, (int)json4["cancelledPrescriptionCount"]!));
        AssertDraftRow(Assert.Single(Arr(json4, "recordDrafts")), "架空 医師二", mine: false);
        AssertDraftRow(Assert.Single(Arr(json4, "prescriptionDrafts")), "架空 医師二", mine: false);
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-006")]
    [Trait("Hazard", "HZ-010")]
    [Trait("Hazard", "HZ-113")]
    public async Task PV16_two_patients_with_the_same_kana_on_the_same_days_each_get_only_their_own_visits_records_addenda_and_prescriptions()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var mine = new List<(string P, string[] Marks, string[] Ids, string Previous)>();
        foreach (var person in new[] { 1, 2 }) // カナが同じで生年月日が違う P1・P1'
        {
            var p = (await RegisterOkAsync(s.Clerk, Person(person))).Id;
            var e = await VisitAsync(s, p);
            string[] marks = person == 1 ? ["甲の計画の目印", "甲の追記の目印", "甲の補足の目印"] : ["乙の計画の目印", "乙の追記の目印", "乙の補足の目印"];
            var soap = await SoapAsync(s.Physician, p, e, marks[0]);
            var addendum = await AddendumAsync(s.Physician, soap, marks[1]);
            var (rx, revision) = await RxDraftAsync(s.Physician, m, p, e, marks[2]);
            var version = await FinalizeRxOkAsync(s.Physician, rx, p, e, revision);
            mine.Add((p, marks, [p, e, soap.RecordId, soap.VersionId, addendum.RecordId, rx, version], e));
        }

        await AgeAsync(s.Tenant, 28);
        foreach (var (self, other) in new[] { (mine[0], mine[1]), (mine[1], mine[0]) })
        {
            var today = await VisitAsync(s, self.P);
            var (raw, json) = await PreviousRawAsync(s.Physician, today, self.P);
            Assert.Equal([self.Previous], VisitIds(json));
            AssertEveryPatientIs(json, self.P);
            var visit = VisitOf(json, self.Previous);
            Assert.Equal((1, 1), (RecordIds(visit).Length, RxIds(visit).Length));
            Assert.Equal(self.P, (string)visit["records"]![0]!["addenda"]![0]!["patientId"]!); // 追記の行も患者を持つ（画面の照らし。6.7）
            Assert.All(self.Marks, mark => Assert.Contains(mark, raw, StringComparison.Ordinal));
            Assert.All(other.Marks, mark => Assert.DoesNotContain(mark, raw, StringComparison.Ordinal));
            Assert.All(other.Ids, id => Assert.DoesNotContain(id, raw, StringComparison.Ordinal));
        }
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    public async Task PV20_a_later_visit_is_told_by_a_flag_only_whether_the_opened_visit_is_today_or_past_and_a_cancelled_one_is_not_counted()
    {
        var (s, m, p) = await OnePatientAsync();
        var past = await VisitAsync(s, p);
        Assert.False((bool)(await PreviousOkAsync(s.Physician, past, p))["hasLaterVisits"]!); // 後の受付なし
        await AgeAsync(s.Tenant, 7);
        var first = await VisitAsync(s, p);
        Assert.False((bool)(await PreviousOkAsync(s.Physician, first, p))["hasLaterVisits"]!);

        // 同じ日の後の受付で、先に処方まで済んだ
        var second = await VisitAsync(s, p, diabetes: true);
        var (rx, revision) = await RxDraftAsync(s.Physician, m, p, second, "後の受付の補足の目印");
        await FinalizeRxOkAsync(s.Physician, rx, p, second, revision);
        var (raw, json) = await PreviousRawAsync(s.Physician, first, p);
        Assert.True((bool)json["hasLaterVisits"]!);
        Assert.True((bool)json["serviceDateIsToday"]!);
        foreach (var hidden in new[] { "後の受付の補足の目印", rx, second }) Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal);

        // 前の日の受付を開いた：後の日の受診がある
        json = await PreviousOkAsync(s.Physician, past, p);
        Assert.True((bool)json["hasLaterVisits"]!);
        Assert.False((bool)json["serviceDateIsToday"]!);

        // 後の受付が取消だけなら、ない
        var other = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var opened = await VisitAsync(s, other);
        await CancelVisitAsync(s, await VisitAsync(s, other, diabetes: true), other);
        Assert.False((bool)(await PreviousOkAsync(s.Physician, opened, other))["hasLaterVisits"]!);
    }

    [Fact]
    [Trait("Req", "REQ-322-2")]
    [Trait("Hazard", "HZ-148")]
    [Trait("Hazard", "HZ-149")]
    public async Task PV21_each_addendum_tells_which_version_it_was_written_for_and_a_cancelled_one_is_only_counted_and_a_draft_is_not_returned()
    {
        var (s, _, p) = await OnePatientAsync();
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var e = await VisitAsync(s, p);
        var soap = await SoapAsync(s.Physician, p, e, "第1版の計画");
        var first = await AddendumAsync(s.Physician, soap, "第1版への追記の目印");
        soap = await CorrectSoapAsync(s.Physician, soap, "第2版の計画");
        var latest = await AddendumAsync(second, soap, "第2版への追記の目印");
        await VoidRecordAsync(s.Physician, await AddendumAsync(s.Physician, soap, "取消した追記の目印"), "追記取消理由の目印");
        await AddendumAsync(second, soap, "追記の下書きの目印", finalize: false);
        await AgeAsync(s.Tenant, 28);

        var (raw, json) = await PreviousRawAsync(s.Physician, await VisitAsync(s, p), p);

        var record = Assert.Single(Arr(VisitOf(json, e), "records"));
        Assert.Equal(2, (int)record["versionNumber"]!);
        var addenda = Arr(record, "addenda");
        Assert.Equal([(first.RecordId, 1, "架空 医師一", "第1版への追記の目印"), (latest.RecordId, 2, "架空 医師二", "第2版への追記の目印")],
            addenda.Select(a => ((string)a["recordId"]!, (int)a["addendumOfVersionNumber"]!, (string)a["author"]!["displayName"]!, (string)a["subjective"]!)).ToArray());
        Assert.All(addenda, a => Assert.Equal(p, (string)a["patientId"]!));
        Assert.All(addenda, a => Assert.NotNull(a["finalizedAt"]));
        Assert.All(addenda, a => Assert.True(a["quotations"] is JsonArray && a.AsObject().ContainsKey("correctionInProgress") && !a.AsObject().ContainsKey("voiding")));
        Assert.Equal(1, (int)record["voidedAddendumCount"]!);
        foreach (var hidden in new[] { "取消した追記の目印", "追記取消理由の目印", "追記の下書きの目印", "第1版の計画" }) Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-141")]
    public async Task PV22_a_correction_in_progress_is_marked_only_on_the_record_and_prescription_being_corrected_and_the_shown_contents_stay_the_finalized_version()
    {
        var (s, m, p) = await OnePatientAsync();
        var correcting = await VisitAsync(s, p);
        var plain = await VisitAsync(s, p, diabetes: true);
        var soap = await SoapAsync(s.Physician, p, correcting, "確定した計画");
        var (rx, v1) = await FinalizedRxAsync(s, m, p, correcting, "1.5");
        await SoapAsync(s.Physician, p, plain);
        await FinalizedRxAsync(s, m, p, plain);
        await StartSoapCorrectionAsync(s.Physician, soap, "訂正中計画の目印");
        await StartAndSaveCorrectionAsync(s, m, rx, p, correcting, v1, "3", "処方訂正中理由の目印");
        await AgeAsync(s.Tenant, 28);

        var (raw, json) = await PreviousRawAsync(s.Physician, await VisitAsync(s, p), p);

        var visit = VisitOf(json, correcting);
        foreach (var row in new[] { Assert.Single(Arr(visit, "records")), Assert.Single(Arr(visit, "prescriptions")) })
        {
            Assert.Equal(1, (int)row["versionNumber"]!);
            var mark = row["correctionInProgress"]!;
            Assert.Equal(["author", "versionNumber"], mark.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(("架空 医師一", 2), ((string)mark["author"]!["displayName"]!, (int)mark["versionNumber"]!));
        }

        Assert.Equal("確定した計画", (string)visit["records"]![0]!["plan"]!);
        Assert.Equal(1.5m, Dec(visit["prescriptions"]![0]!["lines"]![0]!["dose"]!["amount"]));
        AssertNothingHidden(visit); // 訂正の下書きは「まだ一度も確定していない下書き」に数えない
        visit = VisitOf(json, plain);
        Assert.Null(Assert.Single(Arr(visit, "records"))["correctionInProgress"]);
        Assert.Null(Assert.Single(Arr(visit, "prescriptions"))["correctionInProgress"]);
        Assert.DoesNotContain("訂正中計画の目印", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("処方訂正中理由の目印", raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-323-2")]
    [Trait("Hazard", "HZ-121")]
    public async Task PV4_a_record_rewritten_from_a_cancelled_one_points_to_it_by_id_only()
    {
        // 書き直せるのは、別の患者に書いて取消した記録だけ（同じ患者のものは訂正で直す。409 rewrite-same-patient）
        var (s, _, p) = await OnePatientAsync();
        var wrong = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var original = await SoapAsync(s.Physician, wrong, await VisitAsync(s, wrong), "取消元計画の目印");
        await VoidRecordAsync(s.Physician, original);
        var e = await VisitAsync(s, p);
        var created = await OkAsync(s.Physician.PostAsync($"{Enc}/{e}/records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["recordType"] = "physician_soap", ["rewriteOfRecordId"] = original.RecordId,
        }));
        var id = (string)created["recordId"]!;
        var revision = await SaveOkAsync(s.Physician, id, p, e, (int)created["revision"]!, "架空の訴え", "架空の所見", "架空の評価", "書き直した計画", await AcceptedAtAsync(e));
        await OkAsync(FinalizeAsync(s.Physician, id, p, e, revision));
        await AgeAsync(s.Tenant, 28);

        var (raw, json) = await PreviousRawAsync(s.Physician, await VisitAsync(s, p), p);

        var visit = VisitOf(json, e);
        var row = Assert.Single(Arr(visit, "records"));
        Assert.Equal(id, (string)row["recordId"]!);
        Assert.Equal(original.RecordId, row["rewriteOf"] is JsonObject o ? (string?)o["recordId"] : (string?)row["rewriteOf"]);
        Assert.Equal(0, (int)visit["voidedRecordCount"]!); // 取消した元の記録は、別の患者の受付のもの
        foreach (var hidden in new[] { "取消元計画の目印", "別の患者の受付に書いた", wrong, original.EncounterId, original.VersionId }) Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-302-5")]
    [Trait("Hazard", "HZ-142")]
    public async Task PV27_visits_skipped_between_the_previous_visit_and_the_last_finalized_one_are_counted_separately_for_records_and_prescriptions()
    {
        var (s, m, p) = await OnePatientAsync();
        async Task<string> NextAsync(bool diabetes = false)
        {
            await AgeAsync(s.Tenant, 7);
            return await VisitAsync(s, p, diabetes);
        }

        async Task CancelledRxAsync(string e)
        {
            var (rx, v) = await FinalizedRxAsync(s, m, p, e);
            await CancelRxOkAsync(s.Physician, rx, p, e, v);
        }

        // 確定が1件もない：前の全部から数える（日は null、項目そのものは null でない）
        var draftOnly = await VisitAsync(s, p);
        await RxDraftAsync(s.Physician, m, p, draftOnly);
        var plain = await NextAsync();
        var json = await PreviousOkAsync(s.Physician, await NextAsync(), p);
        AssertPrevious(json, "visit", await DayAsync(7), plain);
        AssertPrevious(json, "prescriptions", null);
        AssertPrevious(json, "records", null);
        Assert.Equal((1, 0), (Skipped(json, "prescriptions"), Skipped(json, "records"))); // 処方の下書きは、記録の側では数えない

        // 確定した処方と記録 → 取消だけ（同じ日の別の受付にも取消だけ）→ 下書きだけ → 何もない受診 → 前回（何もない）
        var finalized = await NextAsync();
        await SoapAsync(s.Physician, p, finalized);
        await FinalizedRxAsync(s, m, p, finalized);
        var sameDay = await VisitAsync(s, p, diabetes: true);
        await CancelledRxAsync(sameDay); // 選んだ日の、別の受付が取消だけ：数える
        var cancelled = await NextAsync();
        await CancelledRxAsync(cancelled);
        await VoidRecordAsync(s.Physician, await SoapAsync(s.Physician, p, cancelled));
        await RxDraftAsync(s.Physician, m, p, await NextAsync());
        await NextAsync();
        var previous = await NextAsync();
        await CancelledRxAsync(previous); // 前回の受診の日のものは、間に数えない（その受付の行で分かる）
        json = await PreviousOkAsync(s.Physician, await NextAsync(), p);
        AssertPrevious(json, "visit", await DayAsync(7), previous);
        AssertPrevious(json, "prescriptions", await DayAsync(35), finalized);
        AssertPrevious(json, "records", await DayAsync(35), finalized);
        Assert.Equal((3, 1), (Skipped(json, "prescriptions"), Skipped(json, "records")));
        Assert.Equal(1, (int)VisitOf(json, previous)["cancelledPrescriptionCount"]!);

        // 前回に処方がある：0
        await FinalizedRxAsync(s, m, p, previous);
        json = await PreviousOkAsync(s.Physician, await VisitAsync(s, p, diabetes: true), p);
        AssertPrevious(json, "prescriptions", await DayAsync(7), previous);
        Assert.Equal((0, 1), (Skipped(json, "prescriptions"), Skipped(json, "records")));
    }
}
