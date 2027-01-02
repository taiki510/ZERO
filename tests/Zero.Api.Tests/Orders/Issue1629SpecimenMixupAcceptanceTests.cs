using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：検体の取り違えの記録と、その後に届く・もう結び付いている結果（SC-7・SC-9、SC-2 の取り違えの分。設計メモ 4.3.2・4.4.3・4.4.4）。実装より先に qa が書いた。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Status", "Pending")]
public sealed class Issue1629SpecimenMixupAcceptanceTests : Issue1629SpecimenTestBase
{
    private const HttpStatusCode Conflict = HttpStatusCode.Conflict;
    private const string OtherBirth = "1970-01-01"; // 本人と違う生年月日：自動で結び付かず、手の確かめに回る

    private static JsonNode[] MixupRows(JsonNode order, string specimen = Blood) => SpecimenOf(order, specimen)["mixups"]!.AsArray().Select(m => m!).ToArray();

    private static string? CollectionIdOf(JsonNode row)
    {
        Assert.True(row.AsObject().ContainsKey("collectionId"), "取り違えの行に collectionId の項目がない");
        return (string?)row["collectionId"];
    }

    // ======================= SC-7：記録の道（1)〜(6) =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Req", "REQ-411-3")]
    public async Task SC7_1_a_mixup_recorded_on_a_live_collection_voids_it_and_results_returned_with_the_number_wait_for_a_person()
    {
        var x = await ScSetupAsync();
        var collection = await CollectOneAsync(x.Nurse, x.O1);
        var body = MixupBody(x.O1, Blood, collection);
        var recorded = await CreatedJsonAsync(await MixupAsync(x.Nurse2, x.O1.Id, body)); // 採取を記録した職員でなくてよい
        Assert.Null(LiveOf(recorded, Blood));
        var row = Assert.Single(MixupRows(recorded));
        Assert.Equal((collection, SecretReason, "架空 護"), (CollectionIdOf(row), (string)row["reason"]!, (string)row["reportedBy"]!["displayName"]!));
        var voided = Assert.Single(SpecimenOf(recorded, Blood)["voids"]!.AsArray())!;
        Assert.Equal((collection, "patient_mixup", SecretReason), ((string)voided["collectionId"]!, (string)voided["cause"]!, (string)voided["reason"]!));
        Assert.Equal(new ScRows(1, 1, 1), await ScRowsAsync(x));
        Assert.Equal(1, await CountAuditAsync(x.S.Tenant, "lab_order.specimen_mixup_recorded", x.P1, "succeeded"));
        Assert.Equal(1, await CountAuditAsync(x.S.Tenant, "lab_order.specimen_collection_voided", x.P1, "succeeded"));

        // 送り直しは同じ結果、中身が違えば断る、別の職員の2件目は断る
        await OkJsonAsync(await MixupAsync(x.Nurse2, x.O1.Id, (JsonObject)body.DeepClone()));
        await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse2, x.O1.Id, With((JsonObject)body.DeepClone(), "reason", "別の架空の理由")), Conflict, "request-id-reused");
        await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse, x.O1.Id, MixupBody(x.O1, Blood, collection)), Conflict, "specimen-mixup-already-recorded");

        // 採り直しても、番号の合う結果はどちらの検体のものか分からないので、自動では結び付かない
        await CollectOkAsync(x.Nurse, x.O1, [Blood]);
        await OkJsonAsync(await MixupAsync(x.Nurse2, x.O1.Id, (JsonObject)body.DeepClone())); // 採り直した後に遅れて届いた送り直しも 200
        await ImportResultAsync(x, "SC7-1", ResultRow(x, "SC7-1", x.O1), MixupReason);
        await ImportResultAsync(x, "SC7-1B", ResultRow(x, "SC7-1B", x.O2)); // 対照：取り違えのない、別の患者の指示は結び付く
        Assert.False(await AuditRowsContainAsync(x.S.Tenant, SecretReason));
        AssertLogsDoNotContain(SecretReason, x.O1.Number);
    }

    [Fact]
    [Trait("Req", "REQ-411-3")]
    public async Task SC7_2_a_mixup_noticed_the_next_day_without_any_collection_record_still_stops_the_result()
    {
        var x = await ScSetupAsync();
        await AgeSpecimensAsync(x, 1);
        var recorded = await MixupOkAsync(x.Nurse, x.O1, Blood, null);
        Assert.Null(CollectionIdOf(Assert.Single(MixupRows(recorded))));
        Assert.Equal(new ScRows(0, 0, 1), await ScRowsAsync(x));
        await ImportResultAsync(x, "SC7-2", ResultRow(x, "SC7-2", x.O1, collected: Yesterday(x.C)), MixupReason);
        await ImportResultAsync(x, "SC7-2B", ResultRow(x, "SC7-2B", x.O2, collected: Yesterday(x.C))); // 対照：採取の記録がないだけでは止まらない（4.4.3）

        // 過去の記録から、記録した取り違えが読める（翌日以後に開ける入口。5.1）
        Assert.Single(MixupRows(await HistoryOrderAsync(x.Nurse, x.O1)));
        // 「採取の記録なし」への2件目は作らない
        await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse2, x.O1.Id, MixupBody(x.O1, Blood, null)), Conflict, "specimen-mixup-already-recorded");
    }

    [Fact]
    [Trait("Req", "REQ-411-3")]
    public async Task SC7_3_a_mixup_can_be_added_after_unusable_and_only_the_mixup_record_stops_the_result()
    {
        var x = await ScSetupAsync();
        // 無効だけ（ほかの2つの区分）なら、採り直しの前でも後でも自動で結び付く
        foreach (var cause in new[] { "unusable", "record_error" })
        {
            var o = await OrderAsync(x, x.P1, x.E1);
            await VoidOkAsync(x.Nurse, o, await CollectOneAsync(x.Nurse, o), cause);
            await ImportResultAsync(x, $"SC7-3-{cause}", ResultRow(x, $"SC7-3-{cause}", o));
        }

        var collection = await CollectOneAsync(x.Nurse, x.O1);
        await VoidOkAsync(x.Nurse, x.O1, collection);
        var recorded = await MixupOkAsync(x.Nurse, x.O1, Blood, collection);
        var voided = Assert.Single(SpecimenOf(recorded, Blood)["voids"]!.AsArray())!;
        Assert.Equal("unusable", (string)voided["cause"]!); // 先の区分と理由が残る
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_specimen_collection_void WHERE collection_id = @c AND cause = 'unusable' AND mixup_id IS NULL", ("c", Guid.Parse(collection))));
        await ImportResultAsync(x, "SC7-3", ResultRow(x, "SC7-3", x.O1), MixupReason);
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Req", "REQ-411-3")]
    [Trait("Hazard", "HZ-501")]
    public async Task SC7_4_5_a_mixup_of_the_first_collection_leaves_the_second_one_alive_and_each_collection_can_be_recorded()
    {
        var x = await ScSetupAsync();
        var urine = await CollectOneAsync(x.Nurse, x.O1, UrineSpecimen);
        var first = await CollectOneAsync(x.Nurse, x.O1);
        await VoidOkAsync(x.Nurse, x.O1, first);
        var second = await CollectOneAsync(x.Nurse, x.O1);
        Assert.Equal(0, await LabDueCountAsync(x.Nurse, x.E1));

        // (4) 採り直した後に、1回目を指して記録する：2回目は生きたまま。画面が見ていた「最も新しい採取」は比べない
        var recorded = await MixupOkAsync(x.Nurse, x.O1, Blood, first, latest: first);
        Assert.Equal((Collected, second, urine), ((string)recorded["progress"]!, LiveOf(recorded, Blood), LiveOf(recorded, UrineSpecimen)));
        Assert.Equal(0, await LabDueCountAsync(x.Nurse, x.E1));
        Assert.Equal(first, CollectionIdOf(Assert.Single(MixupRows(recorded))));
        Assert.Equal("unusable", await ScalarAdminAsync("SELECT cause FROM orders.lab_specimen_collection_void WHERE collection_id = @c", ("c", Guid.Parse(first))));
        await ImportResultAsync(x, "SC7-4", ResultRow(x, "SC7-4", x.O1), MixupReason);

        // (5) 2回目も取り違えだった：2行になり、2回目だけが無効になる
        recorded = await MixupOkAsync(x.Nurse, x.O1, Blood, second);
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), MixupRows(recorded).Select(m => CollectionIdOf(m)!).Order(StringComparer.Ordinal));
        Assert.Equal((Ordered, null, urine), ((string)recorded["progress"]!, LiveOf(recorded, Blood), LiveOf(recorded, UrineSpecimen)));
        Assert.Equal(1, await LabDueCountAsync(x.Nurse, x.E1));
        Assert.Equal(new ScRows(3, 2, 2), await ScRowsAsync(x));
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Req", "REQ-411-3")]
    public async Task SC7_6_a_forgotten_first_specimen_can_be_recorded_after_recollection_but_only_when_the_screen_has_seen_the_latest_collection()
    {
        var x = await ScSetupAsync();
        await CollectOkAsync(x.Nurse, x.O1, [UrineSpecimen]);
        var live = await CollectOneAsync(x.Nurse, x.O1);
        // 「採取の記録なし」と見せた後に、ほかの職員が採取を記録した：見直させる
        await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse2, x.O1.Id, MixupBody(x.O1, Blood, null)), Conflict, "specimen-collection-changed");
        var body = MixupBody(x.O1, Blood, null, latest: live);
        var recorded = await CreatedJsonAsync(await MixupAsync(x.Nurse2, x.O1.Id, body));
        Assert.Equal((Collected, live), ((string)recorded["progress"]!, LiveOf(recorded, Blood)));
        Assert.Equal(new ScRows(2, 0, 1), await ScRowsAsync(x));
        await ImportResultAsync(x, "SC7-6", ResultRow(x, "SC7-6", x.O1), MixupReason);

        // 無効にした採取も「最も新しい採取」に数える。送り直しは latestCollectionId が違っても 200
        await VoidOkAsync(x.Nurse, x.O1, live);
        await OkJsonAsync(await MixupAsync(x.Nurse2, x.O1.Id, With((JsonObject)body.DeepClone(), "latestCollectionId", null)));
        var other = await CollectOneAsync(x.Nurse, x.O2);
        await VoidOkAsync(x.Nurse, x.O2, other);
        await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse, x.O2.Id, MixupBody(x.O2, Blood, null)), Conflict, "specimen-collection-changed");
        await MixupOkAsync(x.Nurse, x.O2, Blood, null, latest: other);
    }

    // ======================= SC-2・SC-18：対象の取り違えと入力 =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Hazard", "HZ-001")]
    public async Task SC2_a_mixup_naming_another_patient_visit_order_or_specimen_is_refused_writes_nothing_and_leaves_a_denial()
    {
        var x = await ScSetupAsync();
        var sibling = await OrderAsync(x, x.P1, x.E1);
        var second = await SecondVisitAsync(x, x.P1);
        var (mine, urine) = (await CollectOneAsync(x.Nurse, x.O1), await CollectOneAsync(x.Nurse, x.O1, UrineSpecimen));
        var (theirs, siblings) = (await CollectOneAsync(x.Nurse, x.O2), await CollectOneAsync(x.Nurse, sibling));
        foreach (var (name, body) in new (string, JsonObject)[]
                 {
                     ("本文の患者", With(MixupBody(x.O1, Blood, mine), "patientId", x.P2)),
                     ("本文の受付（別の患者）", With(MixupBody(x.O1, Blood, mine), "encounterId", x.E2)),
                     ("本文の受付（同じ患者の別の受付）", With(MixupBody(x.O1, Blood, mine), "encounterId", second)),
                     ("別の患者の採取", MixupBody(x.O1, Blood, theirs)),
                     ("同じ患者の別の指示の採取", MixupBody(x.O1, Blood, siblings)),
                     ("同じ指示の別の検体の採取", MixupBody(x.O1, Blood, urine)),
                     ("採取の記録なしで別の患者", With(MixupBody(x.O1, Blood, null, mine), "patientId", x.P2)),
                 })
        {
            var raw = await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse, x.O1.Id, body), Conflict, "lab-order-context-mismatch", denied: true);
            Assert.False(raw.Contains(x.O2.Id, StringComparison.OrdinalIgnoreCase) || raw.Contains(x.O2.Number, StringComparison.Ordinal), $"{name}：応答に別の患者の指示がある");
            AssertNoPatientData(raw);
        }

        Assert.Equal(new ScRows(4, 0, 0), await ScRowsAsync(x));
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC18_mixups_of_drafts_or_specimens_not_ordered_and_malformed_bodies_are_refused_and_write_nothing()
    {
        var x = await ScSetupAsync();
        var (draft, _) = await CreateLabOkAsync(x.Doctor, x.E1, x.P1);
        await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse, draft, MixupBody(x.O1, Blood, null)), Conflict, "lab-order-not-finalized");
        await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse, x.O1.Id, MixupBody(x.O1, OtherSpecimen, null)), HttpStatusCode.BadRequest, "specimen-not-in-order");
        JsonObject Body() => MixupBody(x.O1, Blood, null);
        var unknown = Body();
        unknown["cause"] = "patient_mixup"; // 本文の知らない項目
        var noRequest = Body();
        noRequest.Remove("requestId");
        foreach (var body in new[]
                 {
                     unknown, noRequest, With(Body(), "specimen", "serum"), With(Body(), "specimen", null), With(Body(), "reason", null), With(Body(), "reason", " 　 "),
                     With(Body(), "reason", new string('あ', 501)), With(Body(), "collectionId", "x"), With(Body(), "latestCollectionId", "x"),
                 })
            await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse, x.O1.Id, body), HttpStatusCode.BadRequest, []);

        // 取消した指示にも記録できる（4.3）
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, x.O1.Id, x.P1, x.E1, x.O1.Version)).StatusCode);
        await MixupOkAsync(x.Nurse, x.O1, Blood, null);
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC7_double_clicks_and_two_nurses_at_once_record_one_mixup()
    {
        var x = await ScSetupAsync();
        var body = MixupBody(x.O1, Blood, null);
        var sent = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => MixupAsync(x.Nurse, x.O1.Id, (JsonObject)body.DeepClone())));
        Assert.Equal((1, 2), (sent.Count(r => r.StatusCode == HttpStatusCode.Created), sent.Count(r => r.StatusCode == HttpStatusCode.OK)));
        Assert.Equal(1, await AuditCountAsync(x.S.Tenant, "lab_order.specimen_mixup_recorded"));
        var collection = await CollectOneAsync(x.Nurse, x.O2);
        var both = await Task.WhenAll(MixupAsync(x.Nurse, x.O2.Id, MixupBody(x.O2, Blood, collection)), MixupAsync(x.Nurse2, x.O2.Id, MixupBody(x.O2, Blood, collection)));
        await AssertProblemAsync(Assert.Single(both, r => r.StatusCode != HttpStatusCode.Created), Conflict, "specimen-mixup-already-recorded");
        Assert.Equal(new ScRows(1, 1, 2), await ScRowsAsync(x));
    }

    // ======================= SC-7：手で結び付ける（4.4.4） =======================

    /// <summary>(a) O1 を選ぶ、(b) 出し直した指示を選ぶ、(c) 指示なし、(d) O1 が取消した指示。どれでも知らせが出て、理由が要り、並べの後に記録が増えたら断る。</summary>
    [Theory]
    [Trait("Req", "REQ-411-3")]
    [InlineData("a")]
    [InlineData("b")]
    [InlineData("c")]
    [InlineData("d")]
    public async Task SC7_linking_the_result_by_hand_shows_the_mixup_of_the_chosen_and_the_file_order_and_needs_a_reason(string way)
    {
        var x = await ScSetupAsync();
        var reissued = await OrderAsync(x, x.P1, x.E1);
        var collection = await CollectOneAsync(x.Nurse, x.O1);
        await MixupOkAsync(x.Nurse, x.O1, Blood, collection);
        if (way == "d") Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, x.O1.Id, x.P1, x.E1, x.O1.Version)).StatusCode);
        var report = await ImportResultAsync(x, "SC7-H", ResultRow(x, "SC7-H", x.O1), way == "d" ? "order-cancelled" : MixupReason);
        var chosen = way switch { "a" => x.O1.Id, "b" => reissued.Id, _ => null };

        var preview = await LinkPreviewAsync(x.Clerk, report, x.P1);
        var mixup = Assert.Single(MixupsOf(preview));
        AssertFields(["mixupId", "labOrderId", "orderNumber", "orderCancelled", "isFileOrder", "specimen", "collectedAt", "reportedAt", "reportedBy"], mixup, "specimenMixups");
        Assert.Equal((x.O1.Id, x.O1.Number, way == "d", true, Blood, "架空 看子"),
            ((string)mixup["labOrderId"]!, (string)mixup["orderNumber"]!, (bool)mixup["orderCancelled"]!, (bool)mixup["isFileOrder"]!, (string)mixup["specimen"]!, (string)mixup["reportedBy"]!["displayName"]!));
        Assert.NotNull((string?)mixup["collectedAt"]);
        var raw = await (await x.Clerk.GetAsync($"{Reports}/{report}/link-preview?patientId={x.P1}")).Content.ReadAsStringAsync(Ct);
        Assert.Contains(x.O1.Number, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretReason, raw, StringComparison.Ordinal); // 医事職員も読むので、理由の文は返さない

        var ids = ShownMixups(preview, chosen);
        Assert.Equal([(string)mixup["mixupId"]!], ids);
        async Task RefusedAsync(string[]? sent, string? reason, HttpStatusCode status, string code)
        {
            await AssertProblemAsync(await LinkByHandAsync(x, report, x.P1, chosen, sent, reason), status, code);
            Assert.Equal(0, await LiveLinksAsync(x.S.Tenant, report));
        }

        await RefusedAsync(ids, null, HttpStatusCode.BadRequest, "link-reason-required");
        await RefusedAsync(null, "架空の理由", Conflict, "specimen-mixups-changed"); // 知らせを出していない画面
        await RefusedAsync([], "架空の理由", Conflict, "specimen-mixups-changed");
        await RefusedAsync([Guid.NewGuid().ToString()], "架空の理由", Conflict, "specimen-mixups-changed");
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkByHandAsync(x, report, x.P1, chosen, ["x"], "架空の理由")).StatusCode); // 書式の誤り（SC-18）

        await MixupOkAsync(x.Nurse, x.O1, UrineSpecimen, null); // 並べを出した後に増えた
        await RefusedAsync(ids, "架空の理由", Conflict, "specimen-mixups-changed");
        await LinkReadingMixupsAsync(x, report, x.P1, chosen);
        Assert.Equal(1, await LiveLinksAsync(x.S.Tenant, report));
    }

    [Fact]
    [Trait("Req", "REQ-411-3")]
    public async Task SC7_a_result_for_an_order_without_mixups_is_linked_without_the_warning_and_another_patients_mixups_are_never_shown()
    {
        var x = await ScSetupAsync();
        var reissued = await OrderAsync(x, x.P1, x.E1);
        await MixupOkAsync(x.Nurse, x.O1, Blood, null);
        var theirs = (string)Assert.Single(MixupRows(await MixupOkAsync(x.Nurse, x.O2, Blood, null)))["mixupId"]!;

        // 出し直した指示の番号で返り、その指示を選ぶ：O1 の取り違えは関係しない
        var report = await ImportResultAsync(x, "SC7-N1", ResultRow(x, "SC7-N1", reissued, birth: OtherBirth), "demographics-mismatch");
        var preview = await LinkPreviewAsync(x.Clerk, report, x.P1);
        Assert.Equal((x.O1.Id, false), ((string)Assert.Single(MixupsOf(preview))["labOrderId"]!, (bool)MixupsOf(preview)[0]["isFileOrder"]!));
        Assert.Empty(ShownMixups(preview, reissued.Id));
        AssertSuccess(await LinkByHandAsync(x, report, x.P1, reissued.Id, [], "検査会社に確かめた（試験）"));

        // ファイルの番号が別の患者（P1'）の指示：P1 を選んだ応答に、P1' の取り違えは出ない
        var crossed = await ImportResultAsync(x, "SC7-N2", ResultRow(x, "SC7-N2", x.O1, orderRef: x.O2.Number), "patient-order-mismatch");
        var response = await x.Clerk.GetAsync($"{Reports}/{crossed}/link-preview?patientId={x.P1}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(theirs, raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([x.O1.Id], MixupsOf(JsonNode.Parse(raw)!).Select(m => (string)m["labOrderId"]!));
        AssertSuccess(await LinkByHandAsync(x, crossed, x.P1, reissued.Id, [], "検査会社に確かめた（試験）"));
    }

    // ======================= SC-9：もう結び付いている結果 =======================

    /// <summary>(a) この指示、(b) ファイルの番号がこの指示で、指示なし、(c) ファイルの番号がこの指示で、別の指示、(d) 取消した指示の番号の結果を指示なしで。</summary>
    [Theory]
    [Trait("Req", "REQ-411-3")]
    [InlineData("a")]
    [InlineData("b")]
    [InlineData("c")]
    [InlineData("d")]
    public async Task SC9_a_mixup_is_refused_while_a_result_that_may_be_of_that_specimen_is_linked_and_passes_after_unlinking(string way)
    {
        var x = await ScSetupAsync();
        var reissued = await OrderAsync(x, x.P1, x.E1);
        var collection = await CollectOneAsync(x.Nurse, x.O1);
        if (way == "d") Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, x.O1.Id, x.P1, x.E1, x.O1.Version)).StatusCode);
        var row = ResultRow(x, "SC9", x.O1, birth: way is "b" or "c" ? OtherBirth : null);
        var report = await ImportResultAsync(x, "SC9", row, way switch { "a" => null, "d" => "order-cancelled", _ => "demographics-mismatch" });
        if (way != "a") AssertSuccess(await LinkByHandAsync(x, report, x.P1, way == "c" ? reissued.Id : null, [], "検査会社に確かめた（試験）"));
        // 同じ番号で、本来の患者（P1'）に付け直された報告：当てず、返さない
        var moved = await ImportResultAsync(x, "SC9-M", ResultRow(x, "SC9-M", x.O2, orderRef: x.O1.Number), "patient-order-mismatch");
        AssertSuccess(await LinkByHandAsync(x, moved, x.P2, null, [], "検査会社に確かめた（試験）"));
        await ReviewCurrentOkAsync(x.Doctor, report, x.P1);

        foreach (var (target, latest) in new[] { (collection, (string?)null), (null, collection) })
        {
            var viewed = await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded");
            var raw = await AssertNothingWrittenAsync(x, () => MixupAsync(x.Nurse, x.O1.Id, MixupBody(x.O1, Blood, target, latest)), Conflict, "lab-order-has-results");
            var problem = JsonNode.Parse(raw)!;
            Assert.Equal([report], problem["reportIds"]!.AsArray().Select(r => (string)r!));
            foreach (var secret in new[] { "SC9", "7.40", "HbA1c", moved, x.P2, reissued.Id }) Assert.DoesNotContain(secret, raw, StringComparison.OrdinalIgnoreCase);
            AssertNoPatientData(raw);
            Assert.Equal(viewed + 1, await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded")); // 結果があることは患者の情報なので、閲覧の記録を残す（R6）
        }

        // ほかの区分の無効は、結果が付いていても止まらない
        await VoidOkAsync(x.Nurse, x.O1, collection);

        // 看護師が結び付けを取り消せば記録でき、確認した医師には取消の知らせが出る
        AssertSuccess(await UnlinkAsync(x.Nurse, report, 1, x.P1));
        Assert.Contains(await NoticesAsync(x.Doctor), n => (string)n["reportId"]! == report);
        await MixupOkAsync(x.Nurse, x.O1, Blood, collection);
    }

    /// <summary>取り違えの記録と、(1) 自動の取り込み、(2) 別の指示への手の結び付け、(3) 指示なしの結び付けが同時に来ても、知らせのないまま両方は通らない。</summary>
    [Theory]
    [Trait("Req", "REQ-411-3")]
    [InlineData("import")]
    [InlineData("reissued")]
    [InlineData("no-order")]
    public async Task SC9_recording_a_mixup_and_linking_its_result_at_the_same_time_never_both_pass(string way)
    {
        var x = await ScSetupAsync();
        for (var i = 0; i < 5; i++)
        {
            // 手の結び付けが取る受付（出し直した指示の受付）と、取り違えの記録が取る受付（ファイルの番号の指示の受付）を別にする：片方だけのロックでは並ばない
            var visit = await SecondVisitOnceAsync(x);
            var (o, reissued) = (await OrderAsync(x, x.P1, x.E1), await OrderAsync(x, x.P1, visit));
            var accession = $"SC9-C{i}";
            var automatic = way == "import";
            var row = ResultRow(x, accession, o, birth: automatic ? null : OtherBirth);
            var report = automatic ? null : await ImportResultAsync(x, accession, row, "demographics-mismatch");
            var mixups = (await ScRowsAsync(x)).Mixups;

            Func<Task> link = automatic
                ? async () => await ImportOkAsync(x.Clerk, Batch(row))
                : async () =>
                {
                    var response = await LinkByHandAsync(x, report!, x.P1, way == "reissued" ? reissued.Id : null, [], "検査会社に確かめた（試験）");
                    if (response.StatusCode != HttpStatusCode.Created) await AssertProblemAsync(response, Conflict, "specimen-mixups-changed");
                };
            var record = MixupAsync(x.Nurse, o.Id, MixupBody(o, Blood, null));
            await Task.WhenAll(link(), record);
            var recorded = (await record).StatusCode == HttpStatusCode.Created;
            if (!recorded) await AssertProblemAsync(await record, Conflict, "lab-order-has-results");
            report ??= await ReportIdAsync(x.C, accession);
            var linked = await LiveLinksAsync(x.S.Tenant, report) == 1;
            Assert.True(recorded != linked, $"{i}回目：取り違えの記録 {recorded}、結び付き {linked}");
            Assert.Equal(mixups + (recorded ? 1 : 0), (await ScRowsAsync(x)).Mixups);
            if (automatic && recorded) Assert.Equal(MixupReason, await ReasonOfAsync(x.C, accession));
        }
    }

    private string? _visit;

    private async Task<string> SecondVisitOnceAsync(ScCtx x) => _visit ??= await SecondVisitAsync(x, x.P1);

    // ======================= 申し送り（#1672 のセキュリティ R2） =======================

    /// <summary>まだ付けていない番号どうしは、番号の文字で比べる：取り消した検体と同じ番号の送り直しは、採取日が違っても知らせる。</summary>
    [Fact]
    [Trait("Req", "REQ-411-3")]
    public async Task Resend_with_the_same_unissued_number_warns_about_the_undone_link_even_with_another_collection_day()
    {
        var x = await ScSetupAsync();
        var (unissued, another) = (N.TextOfBody(500), N.TextOfBody(501));
        var first = await ImportResultAsync(x, "UN-1", ResultRow(x, "UN-1", x.O1, orderRef: unissued, collected: Yesterday(x.C)), "order-not-found");
        AssertSuccess(await LinkByHandAsync(x, first, x.P1, null, [], "検査会社に確かめた（試験）"));
        AssertSuccess(await UnlinkAsync(x.Clerk, first, 1, x.P1));
        var resent = await ImportResultAsync(x, "UN-2", ResultRow(x, "UN-2", x.O1, orderRef: unissued), "order-not-found");
        var other = await ImportResultAsync(x, "UN-3", ResultRow(x, "UN-3", x.O1, orderRef: another), "order-not-found");
        Assert.Single(ArrayOf(await LinkPreviewAsync(x.Clerk, resent, x.P1), "sameSpecimenUnlinks"));
        Assert.Empty(ArrayOf(await LinkPreviewAsync(x.Clerk, other, x.P1), "sameSpecimenUnlinks")); // 対照：別の番号・別の採取日
    }
}
