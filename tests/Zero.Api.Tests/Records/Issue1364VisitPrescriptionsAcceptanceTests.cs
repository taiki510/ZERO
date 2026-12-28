using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 前の受診の処方を読む口 IVisitPrescriptions（#1364、リスクA。設計メモ 7.5）と、口が失敗した・読めない・別の患者のものを返したときの応答、
/// 読みの途中に確定が入った場合。前提は <see cref="Issue1364TestBase"/>、口の呼び方と差し替えは <see cref="VisitPrescriptionsProbe"/>。
/// </summary>
[Trait("Issue", "1364")]
[Trait("Status", "Pending")]
public sealed class Issue1364VisitPrescriptionsAcceptanceTests : Issue1364TestBase
{
    private readonly VisitPrescriptionsProbe _probe = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        _probe.Configure(builder);
    }

    private static async Task<(bool CanRead, int States, int Contents)> CallAsync(Browser browser, string patient, string encounter, string version)
    {
        var json = await OkAsync(browser.PostAsync(VisitPrescriptionsProbe.Query(patient, encounter, version)));
        return ((bool)json["canRead"]!, (int)json["states"]!, (int)json["contents"]!);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task PV8_the_port_itself_answers_nothing_to_staff_who_cannot_read_prescriptions()
    {
        VisitPrescriptionsProbe.AssertExists();
        var (s, m, p) = await OnePatientAsync();
        var e = await VisitAsync(s, p);
        var (_, version) = await FinalizedRxAsync(s, m, p, e);
        Assert.Equal((true, 1, 1), await CallAsync(s.Physician, p, e, version)); // 準備の確かめ：医師なら読める
        foreach (var (user, role) in new[] { ("test-user-21", Role.Nurse), ("test-user-22", Role.Dietitian) })
        {
            var (browser, _) = await LoginStaffAsync(s.Tenant, user, "架空 職員", role);
            Assert.Equal((false, 0, 0), await CallAsync(browser, p, e, version));
        }
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task PV8_when_prescriptions_cannot_be_read_their_items_are_null_not_empty_and_only_the_kind_name_is_told()
    {
        VisitPrescriptionsProbe.AssertExists();
        var (s, m, p) = await OnePatientAsync();
        var e = await VisitAsync(s, p);
        var soap = await SoapAsync(s.Physician, p, e);
        var (rx, version) = await FinalizedRxAsync(s, m, p, e);
        await AgeAsync(s.Tenant, 28);
        var today = await VisitAsync(s, p);
        _probe.Hook = (method, args, original) => method == "CanReadAsync" ? Task.FromResult(false) : original(args);

        var (raw, json) = await PreviousRawAsync(s.Physician, today, p);

        Assert.Equal(["prescription"], Arr(json, "omittedItemTypes").Select(x => (string)x!).ToArray());
        var visit = VisitOf(json, e);
        foreach (var name in new[] { "prescriptions", "cancelledPrescriptionCount", "prescriptionDrafts" })
            Assert.True(visit.AsObject().TryGetPropertyValue(name, out var value) && value is null, $"{name} が null でない（空の配列や 0 は「処方なし」と読まれる）");
        Assert.True(json["previous"]!.AsObject().TryGetPropertyValue("prescriptions", out var previous) && previous is null, "previous.prescriptions が null でない");
        Assert.DoesNotContain(rx, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(version, raw, StringComparison.Ordinal);
        Assert.Equal([soap.RecordId], RecordIds(visit)); // 記録は出る
        AssertPrevious(json, "records", await DayAsync(28), e);
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-113")]
    public async Task PV16_the_port_gives_nothing_for_another_patients_visit_or_version_and_an_answer_about_another_patient_fails_the_whole_read()
    {
        VisitPrescriptionsProbe.AssertExists();
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var (p1, p2) = ((await RegisterOkAsync(s.Clerk, Person(1))).Id, (await RegisterOkAsync(s.Clerk, Person(2))).Id);
        var (e1, e2) = (await VisitAsync(s, p1), await VisitAsync(s, p2));
        await SoapAsync(s.Physician, p1, e1);
        var (rx1, v1) = await FinalizedRxAsync(s, m, p1, e1);
        var (rx2, revision) = await RxDraftAsync(s.Physician, m, p2, e2, "乙の補足の目印");
        var v2 = await FinalizeRxOkAsync(s.Physician, rx2, p2, e2, revision);
        Assert.Equal((true, 1, 1), await CallAsync(s.Physician, p2, e2, v2));
        Assert.Equal((true, 0, 0), await CallAsync(s.Physician, p1, e2, v2)); // P1 の患者に、P1' の受付と版

        await AgeAsync(s.Tenant, 28);
        var today = await VisitAsync(s, p1);
        Assert.Equal([rx1], RxIds(VisitOf(await PreviousOkAsync(s.Physician, today, p1), e1)));
        // 口が別の患者の項目を返したら、応答全体を返さない（7.7）
        foreach (var broken in new[] { "StatesAsync", "ContentsAsync" })
        {
            var before = await ViewsAsync(s.Tenant);
            _probe.Hook = (method, args, original) => method == broken
                ? original([VisitPrescriptionsProbe.Patient(p2), method == "StatesAsync" ? VisitPrescriptionsProbe.Encounters(e2) : VisitPrescriptionsProbe.VersionRefs(v2), args[2]])
                : original(args);
            using var response = await PreviousAsync(s.Physician, today);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.InternalServerError, $"{broken}：{(int)response.StatusCode} {raw}");
            Assert.All(new[] { "乙の補足の目印", rx2, v2, e2, PlanMark }, hidden => Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal));
            Assert.Equal(before, await ViewsAsync(s.Tenant));
        }

        Assert.NotEqual(v1, v2);
    }

    [Theory]
    [Trait("Req", "REQ-704")]
    [InlineData("StatesAsync")]
    [InlineData("ContentsAsync")]
    public async Task PV17_when_reading_prescriptions_fails_the_whole_read_is_500_and_neither_the_records_alone_nor_a_view_record_is_left(string failing)
    {
        VisitPrescriptionsProbe.AssertExists();
        var (s, m, p) = await OnePatientAsync();
        var e = await VisitAsync(s, p);
        var soap = await SoapAsync(s.Physician, p, e);
        await FinalizedRxAsync(s, m, p, e);
        await AgeAsync(s.Tenant, 28);
        var today = await VisitAsync(s, p);
        var before = await ViewsAsync(s.Tenant);
        _probe.Hook = (method, args, original) => method == failing ? throw new InvalidOperationException("試験：処方の読みの失敗") : original(args);

        using (var response = await PreviousAsync(s.Physician, today))
        {
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.InternalServerError, $"{(int)response.StatusCode} {raw}");
            Assert.All(new[] { PlanMark, soap.RecordId, e, "\"visits\"" }, hidden => Assert.DoesNotContain(hidden, raw, StringComparison.Ordinal));
        }

        Assert.Equal(before, await ViewsAsync(s.Tenant));
        _probe.Hook = null;
        Assert.Equal([e], VisitIds(await PreviousOkAsync(s.Physician, today, p)));
    }

    /// <summary>
    /// PV-28：読みの途中に、別の接続で処方と記録が確定しても「なし」と返らない。照会の順（下書き → 今の版 → 取消）を誤ると、間に確定したものがどちらにも出ない。
    /// どの照会とどの照会の間かを決めうちせず、1番目から順に、すべての照会の直前で1回ずつ確定を割り込ませる。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-302-5")]
    public async Task PV28_a_prescription_and_a_record_finalized_between_any_two_queries_of_the_read_are_returned_as_finalized_or_draft_but_never_as_missing()
    {
        var (s, m, p) = await OnePatientAsync();
        var e = await VisitAsync(s, p);
        await AgeAsync(s.Tenant, 28);
        var today = await VisitAsync(s, p);
        var (reader, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician); // 読む人と確定する人を分ける（同じセッションの行で待ち合わないように）
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var at = 1; at <= 200; at++)
        {
            var (rx, rxRevision) = await RxDraftAsync(s.Physician, m, p, e);
            var (record, recordRevision) = await SoapDraftAsync(s.Physician, p, e, "架空の計画");
            using var commands = new RequestCommands(pauseBefore: at);
            var read = reader.SendAsync(HttpMethod.Get, $"{Enc}/{today}/previous-visits", extraHeader: commands.Header);
            if (await Task.WhenAny(read, commands.Reached) == read)
            {
                Assert.True(at > 1, "照会を1つも数えられていない（部品の誤り）");
                Assert.Equal(HttpStatusCode.OK, (await read).StatusCode);
                break; // 照会の数だけ割り込ませ終えた
            }

            var rxStatus = (await FinalizeRxAsync(s.Physician, rx, p, e, rxRevision)).StatusCode;
            var recordStatus = rxStatus == HttpStatusCode.OK ? (await FinalizeAsync(s.Physician, record, p, e, recordRevision)).StatusCode : rxStatus;
            commands.Release();
            using var response = await read;
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{at}番目：{(int)response.StatusCode} {raw}");
            if (rxStatus == HttpStatusCode.ServiceUnavailable) break; // 読みが閲覧の記録を書く段に入った（監査の錠を持つ）。中身の読みは終わっている
            Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (rxStatus, recordStatus));

            var visit = VisitOf(JsonNode.Parse(raw)!, e);
            foreach (var (kind, ids, drafts, id) in new[] { ("処方", RxIds(visit), Arr(visit, "prescriptionDrafts").Length, rx), ("記録", RecordIds(visit), Arr(visit, "recordDrafts").Length, record) })
            {
                var asFinalized = ids.Contains(id);
                Assert.True(asFinalized ? drafts == 0 : drafts == 1, $"{at}番目の照会の直前に確定した{kind}が、{(asFinalized ? "確定と下書きの両方に出た" : "どちらにも出ない")}");
                Assert.Equal(asFinalized ? at : at - 1, ids.Length); // 前に確定したものは、いつも全部ある
                seen.Add(kind + (asFinalized ? "確定" : "下書き"));
            }
        }

        Assert.True(seen.SetEquals(["処方確定", "処方下書き", "記録確定", "記録下書き"]), $"割り込みが読みの前と後の両方に当たっていない：{string.Join("、", seen)}");
    }

    /// <summary>
    /// PV-28（訂正と取消。PR #1396 のコードの推奨）：読みの途中に訂正が確定しても、前の版が「訂正中」の印なしで今の版のように出ない。取消が入っても、確定にも取消にも出ない順がない。
    /// 割り込ませ方は上の試験と同じ（すべての照会の直前で1回ずつ）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-302-3")]
    [Trait("Req", "REQ-302-4")]
    [Trait("Hazard", "HZ-139")]
    [Trait("Hazard", "HZ-141")]
    public async Task PV28_a_correction_finalized_between_any_two_queries_never_leaves_the_old_version_unmarked_and_a_cancelled_one_is_either_shown_or_counted()
    {
        var (s, m, p) = await OnePatientAsync();
        var e = await VisitAsync(s, p);
        var soap = await SoapAsync(s.Physician, p, e, "架空の計画");
        var (rx, rxVersion) = await FinalizedRxAsync(s, m, p, e);
        await AgeAsync(s.Tenant, 28);
        var today = await VisitAsync(s, p);
        var (reader, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var at = 1; at <= 200; at++)
        {
            // 訂正の下書き（確定する直前）と、取消す記録・処方を1組ずつ用意する。number は今の版の番号
            var number = at;
            var (goneRx, goneRxVersion) = await FinalizedRxAsync(s, m, p, e);
            var goneSoap = await SoapAsync(s.Physician, p, e, "架空の計画（取消す）");
            var correction = await StartAndSaveCorrectionAsync(s, m, rx, p, e, rxVersion);
            var (soapNumber, soapRevision) = await StartSoapCorrectionAsync(s.Physician, soap, "架空の計画（訂正）");
            Assert.Equal((number + 1, number + 1), (correction.VersionNumber, soapNumber));

            using var commands = new RequestCommands(pauseBefore: at);
            var read = reader.SendAsync(HttpMethod.Get, $"{Enc}/{today}/previous-visits", extraHeader: commands.Header);
            if (await Task.WhenAny(read, commands.Reached) == read)
            {
                Assert.True(at > 1, "照会を1つも数えられていない（部品の誤り）");
                Assert.Equal(HttpStatusCode.OK, (await read).StatusCode);
                break;
            }

            var first = await FinalizeRxAsync(s.Physician, rx, p, e, correction.Revision);
            if (first.StatusCode == HttpStatusCode.OK)
            {
                rxVersion = (string)(await JsonOf(first))!["versionId"]!;
                soap = soap with { VersionId = (string)(await OkAsync(FinalizeAsync(s.Physician, soap.RecordId, p, e, soapRevision, versionNumber: soapNumber)))["versionId"]! };
                await CancelRxOkAsync(s.Physician, goneRx, p, e, goneRxVersion);
                await VoidRecordAsync(s.Physician, goneSoap);
            }

            commands.Release();
            using var response = await read;
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{at}番目：{(int)response.StatusCode} {raw}");
            if (first.StatusCode == HttpStatusCode.ServiceUnavailable) break; // 閲覧の記録を書く段に入った。中身の読みは終わっている
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

            var visit = VisitOf(JsonNode.Parse(raw)!, e);
            foreach (var (kind, array, idName, id, goneId, goneCount) in new[]
                     {
                         ("処方", "prescriptions", "prescriptionId", rx, goneRx, "cancelledPrescriptionCount"), ("記録", "records", "recordId", soap.RecordId, goneSoap.RecordId, "voidedRecordCount"),
                     })
            {
                var row = Arr(visit, array).Single(r => (string)r[idName]! == id);
                var (shown, marked) = ((int)row["versionNumber"]!, (int?)row["correctionInProgress"]?["versionNumber"]);
                Assert.True((shown, marked) == (number, number + 1) || (shown, marked) == (number + 1, null),
                    $"{at}番目の照会の直前で第{number + 1}版に訂正した{kind}が、第{shown}版・訂正中 {marked?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "なし"} と出た");
                var live = Arr(visit, array).Any(r => (string)r[idName]! == goneId);
                Assert.True((int)visit[goneCount]! == (live ? at - 1 : at), $"{at}番目の照会の直前で取消した{kind}が、{(live ? "確定と取消の両方に出た" : "どちらにも出ない")}");
                seen.Add(kind + (shown == number ? "訂正前" : "訂正後"));
                seen.Add(kind + (live ? "取消前" : "取消後"));
            }
        }

        Assert.True(seen.Count == 8, $"割り込みが読みの前と後の両方に当たっていない：{string.Join("、", seen)}");
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    public async Task PV19_the_number_of_database_queries_does_not_grow_with_the_number_of_visits()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        async Task<int> CountQueriesAsync(int person, int visits)
        {
            var p = (await RegisterOkAsync(s.Clerk, Person(person))).Id;
            for (var i = 0; i < visits; i++)
            {
                var e = await VisitAsync(s, p);
                await AddendumAsync(s.Physician, await SoapAsync(s.Physician, p, e), "架空の追記");
                await FinalizedRxAsync(s, m, p, e);
                await AgeAsync(s.Tenant, 7);
            }

            var today = await VisitAsync(s, p);
            Assert.Equal(visits, VisitIds(await PreviousOkAsync(s.Physician, today, p)).Length); // 一度読んで、設定などの覚えをそろえる
            // セッションの最後の操作の時刻の書き込みなど、読みと関係のない照会が時々1つ混ざるので、3回読んだうちの最も少ない数で比べる
            var counts = new List<int>();
            for (var i = 0; i < 3; i++)
            {
                using var commands = new RequestCommands();
                using var response = await s.Physician.SendAsync(HttpMethod.Get, $"{Enc}/{today}/previous-visits", extraHeader: commands.Header);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                counts.Add(commands.Count);
            }

            return counts.Min();
        }

        var two = await CountQueriesAsync(1, 2);
        Assert.True(two > 0, "照会を1つも数えられていない（部品の誤り）");
        Assert.Equal(two, await CountQueriesAsync(2, 20));
    }
}
