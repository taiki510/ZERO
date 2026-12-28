using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 前の受診の読みの、件数の切り方と続きの位置（#1364、リスクA。設計メモ 7.3）。抜け・重なりがあると、前の受診が黙って見えなくなる。前提は <see cref="Issue1364TestBase"/>。
/// 中身のない受付をたくさん作るときは、API で作った受付の行を写して過去の日に置く（<see cref="CopyVisitsAsync"/>）。
/// </summary>
[Trait("Issue", "1364")]
[Trait("Status", "Pending")]
public sealed class Issue1364PagingAcceptanceTests : Issue1364TestBase
{
    private const int PageSize = 20; // 7.2：1回に20件の受診

    /// <summary>今日の受付 template を写して、daysAgo のそれぞれの日に中身のない受付を作る。受付の時刻は同じ（同じ日を2つ渡すと、時刻まで同じ2件になる）。</summary>
    private async Task<string[]> CopyVisitsAsync(string template, params int[] daysAgo)
    {
        var ids = daysAgo.Select(_ => Guid.NewGuid()).ToArray();
        await InReplicaAsync(
            [
                """
                INSERT INTO reception.encounter
                SELECT (jsonb_populate_record(e, jsonb_build_object('id', x.id, 'create_request_id', gen_random_uuid(),
                         'service_date', e.service_date - x.d, 'accepted_at', e.accepted_at - make_interval(days => x.d)))).*
                FROM reception.encounter e, unnest(@ids, @days) AS x(id, d) WHERE e.id = @e
                """,
                """
                INSERT INTO reception.encounter_state
                SELECT (jsonb_populate_record(t, jsonb_build_object('encounter_id', x.id))).*
                FROM reception.encounter_state t, unnest(@ids) AS x(id) WHERE t.encounter_id = @e
                """,
            ],
            ("ids", ids), ("days", daysAgo), ("e", Guid.Parse(template)));
        return ids.Select(i => i.ToString()).ToArray();
    }

    private Task CancelDirectAsync(string encounterId) =>
        InReplicaAsync(["UPDATE reception.encounter_state SET status = 'cancelled' WHERE encounter_id = @e"], ("e", Guid.Parse(encounterId)));

    /// <summary>続きがなくなるまで読み、ページごとの受付の ID を返す。</summary>
    private static async Task<List<JsonNode>> AllPagesAsync(Browser physician, string encounterId, string patientId)
    {
        var pages = new List<JsonNode> { await PreviousOkAsync(physician, encounterId, patientId) };
        while ((string?)pages[^1]["nextBefore"] is { } before)
        {
            Assert.True(pages.Count < 10, "続きが終わらない");
            Assert.Equal(VisitIds(pages[^1])[^1], before); // 続きの位置は、出した最後の受付
            pages.Add(await PreviousOkAsync(physician, encounterId, patientId, $"?before={before}"));
        }

        return pages;
    }

    [Theory]
    [Trait("Req", "REQ-302-1")]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(45)]
    public async Task PV14_every_previous_visit_appears_exactly_once_newest_first_even_when_two_visits_at_the_same_time_sit_on_the_page_boundary(int count)
    {
        var (s, _, p) = await OnePatientAsync();
        var today = await VisitAsync(s, p);
        // 20件目と21件目を、同じ日・同じ時刻にする
        var ids = await CopyVisitsAsync(today, Enumerable.Range(1, count).Select(i => i == PageSize + 1 ? PageSize * 7 : i * 7).ToArray());

        var pages = await AllPagesAsync(s.Physician, today, p);

        Assert.Equal(count == 0 ? 1 : (count + PageSize - 1) / PageSize, pages.Count);
        Assert.All(pages.SkipLast(1), page => Assert.Equal(PageSize, VisitIds(page).Length));
        var shown = pages.SelectMany(page => Arr(page, "visits")).ToArray();
        Assert.Equal(ids.Order(StringComparer.Ordinal), shown.Select(v => (string)v["encounterId"]!).Order(StringComparer.Ordinal)); // 抜けず、重ならない
        var times = shown.Select(v => v["acceptedAt"]!.GetValue<DateTimeOffset>()).ToArray();
        Assert.Equal(times.OrderDescending(), times);
        AssertPrevious(pages[0], "visit", count == 0 ? null : await DayAsync(7), count == 0 ? [] : [ids[0]]);
        // 続きの読みは、前回の指定を返さない（前回は最初の読みの1か所で決める）
        Assert.All(pages.Skip(1), page => Assert.True(page["previous"] is null && VisitIds(page, "referencedVisits").Length == 0));
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    public async Task PV14_cancelling_the_visit_at_the_page_boundary_between_two_reads_neither_drops_nor_repeats_another_visit()
    {
        var (s, _, p) = await OnePatientAsync();
        var today = await VisitAsync(s, p);
        var ids = await CopyVisitsAsync(today, Enumerable.Range(1, 25).ToArray());
        var first = await PreviousOkAsync(s.Physician, today, p);
        var before = (string)first["nextBefore"]!;
        Assert.Equal(ids[PageSize - 1], before);

        await CancelDirectAsync(before);
        await CancelDirectAsync(ids[2]); // 出し終えた受付の取消で、続きがずれない

        var second = await PreviousOkAsync(s.Physician, today, p, $"?before={before}");
        Assert.Equal(ids.Skip(PageSize).ToArray(), VisitIds(second));
        Assert.Null(second["nextBefore"]);
        // 読み直すと、取消した2件が消えて詰まる
        var remaining = ids.Where(i => i != before && i != ids[2]).Take(PageSize).ToArray();
        Assert.Equal(remaining, VisitIds(await PreviousOkAsync(s.Physician, today, p)));
    }

    [Fact]
    [Trait("Req", "REQ-302-5")]
    [Trait("Hazard", "HZ-142")]
    public async Task PV14_PV27_a_prescription_finalized_thirty_visits_ago_is_still_found_with_its_contents_and_skipped_visits_beyond_the_page_are_counted()
    {
        var (s, m, p) = await OnePatientAsync();
        var far = await VisitAsync(s, p);
        var soap = await SoapAsync(s.Physician, p, far, "遠い受診の計画");
        var (rx, version) = await FinalizedRxAsync(s, m, p, far);
        await AgeAsync(s.Tenant, 1);
        var skipped = await VisitAsync(s, p); // 間の受診：処方の取消だけ。20件の外
        var (gone, goneVersion) = await FinalizedRxAsync(s, m, p, skipped);
        await CancelRxOkAsync(s.Physician, gone, p, skipped, goneVersion);
        await AgeAsync(s.Tenant, 29);
        var today = await VisitAsync(s, p);
        var between = await CopyVisitsAsync(today, Enumerable.Range(1, 28).ToArray());

        var json = await PreviousOkAsync(s.Physician, today, p);

        Assert.Equal(between.Take(PageSize).ToArray(), VisitIds(json));
        AssertPrevious(json, "visit", await DayAsync(1), between[0]);
        AssertPrevious(json, "prescriptions", await DayAsync(30), far);
        AssertPrevious(json, "records", await DayAsync(30), far);
        Assert.Equal((1, 0), (Skipped(json, "prescriptions"), Skipped(json, "records")));
        Assert.Equal([far], VisitIds(json, "referencedVisits")); // 並びには足さず、別に中身を返す
        var visit = VisitOf(json, far, "referencedVisits");
        AssertVisitFacts(await GetEncounterAsync(s.Clerk, far), visit);
        Assert.Equal((rx, version), ((string)Arr(visit, "prescriptions").Single()["prescriptionId"]!, (string)visit["prescriptions"]![0]!["versionId"]!));
        Assert.Equal((soap.RecordId, "遠い受診の計画"), ((string)Arr(visit, "records").Single()["recordId"]!, (string)visit["records"]![0]!["plan"]!));

        // 続きの並びにも、同じ受診が1回だけ出る
        string[] rest = [.. between.Skip(PageSize), skipped, far];
        Assert.Equal(rest, VisitIds(await PreviousOkAsync(s.Physician, today, p, $"?before={between[PageSize - 1]}")));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-006")]
    [Trait("Hazard", "HZ-011")]
    public async Task PV15_a_continuation_that_is_not_an_earlier_visit_of_the_same_patient_is_the_same_400_for_every_reason_and_leaves_no_view_record()
    {
        var (s, _, p) = await OnePatientAsync();
        var other = (await RegisterOkAsync(s.Clerk, Person(2))).Id; // 同じ読みの別の患者
        var earlier = await VisitAsync(s, p);
        var othersEarlier = await VisitAsync(s, other);
        var clinic2 = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var p2 = (await RegisterOkAsync(clinic2.Clerk, Person(1))).Id;
        var elsewhere = await VisitAsync(clinic2, p2);
        await AgeAsync(s.Tenant, 28);
        await AgeAsync(clinic2.Tenant, 28);
        var opened = await VisitAsync(s, p);
        var sameDayLater = await VisitAsync(s, p, diabetes: true);

        // 準備の確かめ：正しい位置なら読める
        Assert.Empty(VisitIds(await PreviousOkAsync(s.Physician, opened, p, $"?before={earlier}")));
        var views = await ViewsAsync(s.Tenant);
        string? body = null;
        foreach (var (because, before) in new[]
                 {
                     ("別の患者の受付", othersEarlier), ("別の医療機関の受付", elsewhere), ("同じ日の後の受付", sameDayLater), ("パスの受付自身", opened),
                     ("ない受付", Guid.NewGuid().ToString()), ("空", ""), ("形の誤り", "20"),
                 })
        {
            using var response = await PreviousAsync(s.Physician, opened, $"?before={before}");
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{because}：{(int)response.StatusCode} {raw}");
            Assert.True(JsonNode.Parse(raw)!["errors"]?["before"] is not null, $"{because}：errors に before がない {raw}");
            Assert.True(body is null || ApiIsolationAssertions.BodiesEqualIgnoringTraceId(body, raw), $"{because}：ほかの理由と本文が違う {raw}"); // どれが違うかを返さない
            AssertNoPatientData(raw);
            body = raw;
        }

        Assert.Equal(views, await ViewsAsync(s.Tenant));
        // 後の日の受付も指せない（前の日の受付を開いた）
        Assert.Equal(HttpStatusCode.BadRequest, (await PreviousAsync(s.Physician, earlier, $"?before={opened}")).StatusCode);
    }
}
