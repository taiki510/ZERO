using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：検体の採取の記録と、採取を無効にする操作（SC-1・SC-2・SC-11・SC-18。設計メモ 4.2・4.3.1・4.5・7節）。
/// 取り違えの記録は <see cref="Issue1629SpecimenMixupAcceptanceTests"/>。推測した点は <see cref="Issue1629SpecimenTestBase"/> の頭。実装より先に qa が書いた。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Status", "Pending")]
public sealed class Issue1629SpecimenCollectionAcceptanceTests : Issue1629SpecimenTestBase
{
    // ======================= SC-1：誰が・いつ・どの受付で・どの検体を =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC1_recording_a_collection_keeps_who_when_and_where_and_the_order_becomes_collected_only_when_every_specimen_is_collected()
    {
        var x = await ScSetupAsync();
        var start = (DateTime)(await ScalarAdminAsync("SELECT now()"))!;
        var before = await ListedOrderAsync(x.Nurse, x.O1);
        Assert.Equal(Ordered, (string)before["progress"]!);
        Assert.Equal([Blood, UrineSpecimen], SpecimenNames(before));
        Assert.Equal((null, null), (LiveOf(before, Blood), LiveOf(before, UrineSpecimen)));
        Assert.Equal(["HbA1c"], SpecimenOf(before, Blood)["testNames"]!.AsArray().Select(t => (string)t!));
        Assert.Equal(["尿一般"], SpecimenOf(before, UrineSpecimen)["testNames"]!.AsArray().Select(t => (string)t!));

        // 血液だけ：進み具合は変わらず、血液の採取だけが出る
        var first = await CollectOkAsync(x.Nurse, x.O1, [Blood]);
        Assert.Equal((x.O1.Id, Ordered), ((string)first["labOrderId"]!, (string)first["progress"]!));
        var blood = SpecimenOf(first, Blood)["collection"]!;
        Assert.Equal(("架空 看子", x.NurseStaff.StaffId.ToString(), x.E1), ((string)blood["collectedBy"]!["displayName"]!, (string)blood["collectedBy"]!["staffId"]!, (string)blood["encounterId"]!));
        Assert.Null(LiveOf(first, UrineSpecimen));

        var id = (string)blood["collectionId"]!;
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM orders.lab_specimen_collection WHERE id = @c AND tenant_id = @t AND lab_order_id = @o AND patient_id = @p AND encounter_id = @e
              AND specimen = 'blood' AND attempt_no = 1 AND collected_by = @by AND collected_at BETWEEN @from AND now()
            """, ("c", Guid.Parse(id)), ("t", x.S.Tenant.Id), ("o", Guid.Parse(x.O1.Id)), ("p", Guid.Parse(x.P1)), ("e", Guid.Parse(x.E1)), ("by", x.NurseStaff.StaffId), ("from", start)));

        // 残りの尿を医師が記録すると、全部の検体がそろって「検体採取済み」になる
        var second = await CollectOkAsync(x.Doctor, x.O1, [UrineSpecimen]);
        Assert.Equal(Collected, (string)second["progress"]!);
        Assert.Equal("架空 医師一", (string)SpecimenOf(second, UrineSpecimen)["collection"]!["collectedBy"]!["displayName"]!);

        // どの読みにも同じ状態と番号が出る：受付の一覧・「本日の検査」・過去の記録
        foreach (var (where, row) in new (string, JsonNode)[]
                 {
                     ("一覧", await ListedOrderAsync(x.Doctor, x.O1)), ("本日の検査", (await DueOrderAsync(x.Nurse, x.E1, x.O1.Id))!), ("過去の記録", await HistoryOrderAsync(x.Nurse, x.O1)),
                 })
        {
            Assert.True((string?)row["orderNumber"] == x.O1.Number, $"{where}：番号が {row["orderNumber"]}");
            Assert.True((string?)row["progress"] == Collected, $"{where}：進み具合が {row["progress"]}");
            Assert.True(LiveOf(row, Blood) == id, $"{where}：血液の採取が違う");
            Assert.Equal("架空 医師一", (string)SpecimenOf(row, UrineSpecimen)["collection"]!["collectedBy"]!["displayName"]!);
        }

        Assert.Equal(2, await AuditCountAsync(x.S.Tenant, "lab_order.specimen_collected"));
        Assert.Equal(2, await CountAuditAsync(x.S.Tenant, "lab_order.specimen_collected", x.P1, "succeeded"));
        Assert.Equal(Ordered, (string)(await ListedOrderAsync(x.Nurse, x.O2))["progress"]!); // 別の患者の指示は動かない
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_specimen_collection WHERE patient_id = @p", ("p", Guid.Parse(x.P2))));
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Req", "REQ-411-2")]
    public async Task SC1_three_kinds_can_be_recorded_at_once_and_the_number_is_returned_at_finalization_and_on_the_cancelled_row()
    {
        var x = await ScSetupAsync();
        var (id, revision) = await CreateLabOkAsync(x.Doctor, x.E1, x.P1);
        revision = await SaveLabOkAsync(x.Doctor, id, LabSaveBody(x.P1, x.E1, revision, "same_day", "outside", null, LabItem(x.C.M, 1, Hba1c), LabItem(x.C.M, 2, Urine), LabItem(x.C.M, 3, OtherTest), LabItem(x.C.M, 4, Fpg)));
        var finalized = await OkJsonAsync(await FinalizeLabAsync(x.Doctor, id, x.P1, x.E1, revision));
        var o = new LabOrder(id, (string)finalized["versionId"]!, (string)finalized["orderNumber"]!, x.P1, x.E1);
        Assert.Equal(await N.TextOfAsync(Root.Database, id), o.Number);

        var body = await CollectOkAsync(x.Nurse, o, [UrineSpecimen, OtherSpecimen, Blood]);
        Assert.Equal(Collected, (string)body["progress"]!);
        Assert.Equal(3, new[] { Blood, UrineSpecimen, OtherSpecimen }.Select(s => LiveOf(body, s)).Where(c => c is not null).Distinct().Count());
        Assert.Equal(["HbA1c", "空腹時血糖"], SpecimenOf(body, Blood)["testNames"]!.AsArray().Select(t => (string)t!).Order(StringComparer.Ordinal)); // 同じ検体の検査は1行にまとまる

        // 採取の後でも医師は指示を取り消せ（4.5）、採取の行は残る
        var rows = await ScRowsAsync(x);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, o.Id, o.P, o.E, o.Version)).StatusCode);
        Assert.Equal(rows, await ScRowsAsync(x));
        var cancelled = await ListedOrderAsync(x.Nurse, o, "cancelled");
        Assert.Equal(o.Number, (string)cancelled["orderNumber"]!);
    }

    /// <summary>「次回の受診時」の指示を、次の受付で採る。採取には採った受付が残り（2.5）、その受付は生きている採取がある間は取り消せない（4.5、SC-11）。</summary>
    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC11_a_visit_where_a_specimen_of_an_earlier_order_was_collected_cannot_be_cancelled_until_the_collection_is_voided()
    {
        var x = await ScSetupAsync();
        var visit = await SecondVisitAsync(x, x.P1);
        var o = await OrderAsync(x, x.P1, x.E1, [Hba1c], "next_visit");
        await ShiftServiceDateAsync(x.E1, -7);
        await ExecAdminAsync("UPDATE orders.lab_order SET service_date = service_date - 7 WHERE encounter_id = @e", ("e", Guid.Parse(x.E1)));
        var collection = await CollectOneAsync(x.Nurse, o, Blood, visit);
        Assert.Equal(Guid.Parse(visit), await ScalarAdminAsync("SELECT encounter_id FROM orders.lab_specimen_collection WHERE id = @c", ("c", Guid.Parse(collection))));
        Assert.Equal(visit, (string)SpecimenOf((await DueOrderAsync(x.Nurse, visit, o.Id))!, Blood)["collection"]!["encounterId"]!);

        var refused = await CancelAsync(x.Clerk, visit, x.P1, "架空の理由：誤って受付した");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = (await JsonOf(refused))!;
        Assert.Equal(ProblemOf("encounter-has-records"), (string)problem["type"]!);
        Assert.Equal(["specimen_collection"], problem["remainingRecordKinds"]!.AsArray().Select(k => (string)k!));

        await VoidOkAsync(x.Nurse, o, collection, "record_error", visit);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(x.Clerk, visit, x.P1, "架空の理由：誤って受付した")).StatusCode);
    }

    /// <summary>採取と受付の取消が同時に来ても、取り消した受付に生きている採取は残らない。</summary>
    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC11_collecting_and_cancelling_the_visit_at_the_same_time_never_leaves_a_live_collection_on_a_cancelled_visit()
    {
        var x = await ScSetupAsync();
        for (var i = 0; i < 4; i++)
        {
            var o = await OrderAsync(x, x.P1, x.E1, [Hba1c]);
            var visit = await SecondVisitAsync(x, x.P1);
            var cancel = CancelAsync(x.Clerk, visit, x.P1, "架空の理由：誤って受付した");
            var collect = CollectAsync(x.Nurse, o.Id, CollectBody(o, visit, Blood));
            await Task.WhenAll(cancel, collect);
            var (cancelled, collected) = ((await cancel).StatusCode == HttpStatusCode.OK, (await collect).StatusCode == HttpStatusCode.Created);
            Assert.True(cancelled != collected, $"受付の取消 {(int)(await cancel).StatusCode}、採取 {(int)(await collect).StatusCode}");
            if (!cancelled)
            {
                await VoidOkAsync(x.Nurse, o, LiveOf(await ListedOrderAsync(x.Nurse, o), Blood)!, "record_error", visit);
                Assert.Equal(HttpStatusCode.OK, (await CancelAsync(x.Clerk, visit, x.P1, "架空の理由：誤って受付した")).StatusCode);
            }
            else await AssertProblemAsync(await collect, HttpStatusCode.Conflict, "encounter-cancelled");
        }
    }

    // ======================= SC-2：患者・受付・番号の取り違え =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Req", "REQ-411-3")]
    [Trait("Hazard", "HZ-001")]
    public async Task SC2_a_collection_naming_another_patient_visit_or_number_is_refused_writes_nothing_and_leaves_a_denial()
    {
        var x = await ScSetupAsync();
        var sibling = await OrderAsync(x, x.P1, x.E1); // 同じ患者の別の指示
        const HttpStatusCode Conflict = HttpStatusCode.Conflict;
        foreach (var (name, body, code) in new (string, JsonObject, string)[]
                 {
                     ("本文の患者だけが違う", With(CollectBody(x.O1, x.E1, Blood), "patientId", x.P2), "lab-order-context-mismatch"),
                     ("採取する受付だけが別の患者", CollectBody(x.O1, x.E2, Blood), "lab-order-context-mismatch"),
                     ("患者と受付が別の患者でそろっている", With(CollectBody(x.O1, x.E2, Blood), "patientId", x.P2), "lab-order-context-mismatch"),
                     ("別の患者のラベルの番号", With(CollectBody(x.O1, x.E1, Blood), "orderNumber", x.O2.Number), "lab-order-number-mismatch"),
                     ("同じ患者の別の指示のラベルの番号", With(CollectBody(x.O1, x.E1, Blood), "orderNumber", sibling.Number), "lab-order-number-mismatch"),
                     ("どこにもない番号", With(CollectBody(x.O1, x.E1, Blood), "orderNumber", N.TextOfBody(777)), "lab-order-number-mismatch"),
                 })
        {
            var raw = await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, x.O1.Id, body), Conflict, code, denied: true);
            foreach (var secret in new[] { x.P2, x.C.N2, x.O2.Id, x.O2.Number, sibling.Id }) Assert.False(raw.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{name}：応答に別の記録の値がある");
            AssertNoPatientData(raw);
        }

        // 番号の形の誤りは 400 か 409（S3）。患者番号（K なし）を打っても通らない
        foreach (var number in new[] { N.Text(N.WrongCheckDigit(13)), x.C.N1, "", "K" })
            Assert.Contains((await CollectAsync(x.Nurse, x.O1.Id, With(CollectBody(x.O1, x.E1, Blood), "orderNumber", number))).StatusCode, new[] { HttpStatusCode.BadRequest, Conflict });
        Assert.Equal(new ScRows(0, 0, 0), await ScRowsAsync(x));

        // 対照：人が打った書き方の違い（全角・小文字・空白・ハイフン）は直して読み、正しい組なら通る
        var digits = x.O1.Number[1..];
        var typed = "ｋ " + digits[..3] + "-" + new string(digits[3..].Select(d => (char)(d - '0' + '０')).ToArray());
        await CreatedJsonAsync(await CollectAsync(x.Nurse, x.O1.Id, With(CollectBody(x.O1, x.E1, Blood), "orderNumber", typed)));
        Assert.Equal(new ScRows(1, 0, 0), await ScRowsAsync(x));
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Hazard", "HZ-001")]
    public async Task SC2_voiding_a_collection_while_naming_another_patient_or_visit_is_refused_writes_nothing_and_leaves_a_denial()
    {
        var x = await ScSetupAsync();
        var second = await SecondVisitAsync(x, x.P1);
        var collection = await CollectOneAsync(x.Nurse, x.O1);
        foreach (var body in new[]
                 {
                     With(VoidBody(x.O1, "unusable"), "patientId", x.P2), VoidBody(x.O1, "unusable", x.E2), With(VoidBody(x.O1, "unusable", x.E2), "patientId", x.P2),
                     VoidBody(x.O1, "unusable", second), // 同じ患者の、採取した受付でない受付
                 })
            await AssertNothingWrittenAsync(x, () => VoidAsync(x.Nurse, collection, body), HttpStatusCode.Conflict, "lab-order-context-mismatch", denied: true);
        Assert.Equal(collection, LiveOf(await ListedOrderAsync(x.Nurse, x.O1), Blood));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task SC2_orders_and_collections_of_another_clinic_are_404_with_the_same_body_as_missing_ones()
    {
        var x = await ScSetupAsync();
        var other = await ScSetupAsync("kakuu-02", "架空第二クリニック");
        var theirs = await CollectOneAsync(other.Nurse, other.O1);
        var missing = Guid.NewGuid().ToString();
        var here = (await ScRowsAsync(x), await ScRowsAsync(other));
        foreach (var (name, send) in new (string, Func<string, string, Task<HttpResponseMessage>>)[]
                 {
                     ("採取", (order, _) => CollectAsync(x.Nurse, order, CollectBody(x.O1, x.E1, Blood))),
                     ("無効", (_, collection) => VoidAsync(x.Nurse, collection, VoidBody(x.O1, "unusable"))),
                     ("取り違え（指示）", (order, _) => MixupAsync(x.Nurse, order, MixupBody(x.O1, Blood, null))),
                     ("取り違え（採取）", (_, collection) => MixupAsync(x.Nurse, x.O1.Id, MixupBody(x.O1, Blood, collection))),
                     ("印刷", (order, _) => PrintAsync(x.Nurse, order, PrintBody(x.O1))),
                 })
        {
            using var absent = await send(missing, missing);
            using var foreign = await send(other.O1.Id, theirs);
            Assert.True((absent.StatusCode, foreign.StatusCode) == (HttpStatusCode.NotFound, HttpStatusCode.NotFound), $"{name}：{(int)absent.StatusCode}・{(int)foreign.StatusCode}");
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await absent.Content.ReadAsStringAsync(Ct), await foreign.Content.ReadAsStringAsync(Ct)), $"{name}：本文が違う");
        }

        Assert.Equal(here, (await ScRowsAsync(x), await ScRowsAsync(other)));
    }

    // ======================= 受付と指示の状態 =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC2_only_todays_uncancelled_visits_can_record_a_collection_whatever_the_stage_of_the_visit()
    {
        var x = await ScSetupAsync();
        foreach (var status in new[] { "pre_examined", "in_examination", "examination_finished", "awaiting_billing", "settled" })
        {
            var o = await OrderAsync(x, x.P1, x.E1, [Hba1c]);
            Assert.Equal(1, await ExecAdminAsync("UPDATE reception.encounter_state SET status = @s WHERE encounter_id = @e", ("s", status), ("e", Guid.Parse(x.E1))));
            Assert.Equal(Collected, (string)(await CollectOkAsync(x.Nurse, o, [Blood]))["progress"]!);
            await ExecAdminAsync("UPDATE reception.encounter_state SET status = 'accepted' WHERE encounter_id = @e", ("e", Guid.Parse(x.E1)));
        }

        var cancelled = await SecondVisitAsync(x, x.P1);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(x.Clerk, cancelled, x.P1, "架空の理由：誤って受付した")).StatusCode);
        await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, x.O1.Id, CollectBody(x.O1, cancelled, Blood)), HttpStatusCode.Conflict, "encounter-cancelled");
        await AssertNothingWrittenAsync(x, () => PrintAsync(x.Nurse, x.O1.Id, PrintBody(x.O1, cancelled)), HttpStatusCode.Conflict, "encounter-cancelled");

        foreach (var days in new[] { -1, 1 })
        {
            await ShiftServiceDateAsync(x.E2, days);
            await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, x.O2.Id, CollectBody(x.O2, x.E2, Blood)), HttpStatusCode.Conflict, "encounter-not-today");
            await AssertNothingWrittenAsync(x, () => PrintAsync(x.Nurse, x.O2.Id, PrintBody(x.O2)), HttpStatusCode.Conflict, "encounter-not-today");
            await ShiftServiceDateAsync(x.E2, -days);
        }

        await CollectOkAsync(x.Nurse, x.O2, [Blood]); // 対照：今日に戻せば通る
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC2_cancelled_draft_and_other_versions_of_an_order_cannot_be_collected_or_printed()
    {
        var x = await ScSetupAsync();
        var (draft, _) = await CreateLabOkAsync(x.Doctor, x.E1, x.P1);
        var unnumbered = x.O1 with { Id = draft };
        await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, draft, CollectBody(unnumbered, x.E1, Blood)), HttpStatusCode.Conflict, ["lab-order-not-finalized", "lab-order-number-mismatch"]);
        await AssertNothingWrittenAsync(x, () => PrintAsync(x.Nurse, draft, PrintBody(unnumbered)), HttpStatusCode.Conflict, "lab-order-not-finalized");

        var stale = x.O1 with { Version = Guid.NewGuid().ToString() };
        await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, x.O1.Id, CollectBody(stale, x.E1, Blood)), HttpStatusCode.Conflict, "lab-order-version-conflict");
        await AssertNothingWrittenAsync(x, () => PrintAsync(x.Nurse, x.O1.Id, PrintBody(stale)), HttpStatusCode.Conflict, "lab-order-version-conflict");

        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, x.O1.Id, x.P1, x.E1, x.O1.Version)).StatusCode);
        await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, x.O1.Id, CollectBody(x.O1, x.E1, Blood)), HttpStatusCode.Conflict, "lab-order-not-current");
        await AssertNothingWrittenAsync(x, () => PrintAsync(x.Nurse, x.O1.Id, PrintBody(x.O1)), HttpStatusCode.Conflict, "lab-order-not-current");
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC2_collecting_and_cancelling_the_order_at_the_same_time_never_adds_a_collection_after_the_cancellation()
    {
        var x = await ScSetupAsync();
        for (var i = 0; i < 4; i++)
        {
            var o = await OrderAsync(x, x.P1, x.E1, [Hba1c]);
            var rows = await ScRowsAsync(x);
            var cancel = CancelLabAsync(x.Doctor, o.Id, o.P, o.E, o.Version);
            var collect = CollectAsync(x.Nurse, o.Id, CollectBody(o, o.E, Blood));
            await Task.WhenAll(cancel, collect);
            Assert.Equal(HttpStatusCode.OK, (await cancel).StatusCode); // 採取が先でも、医師は取り消せる
            var collected = (await collect).StatusCode == HttpStatusCode.Created;
            if (!collected) await AssertProblemAsync(await collect, HttpStatusCode.Conflict, "lab-order-not-current");
            Assert.Equal(rows.Collections + (collected ? 1 : 0), (await ScRowsAsync(x)).Collections);
        }
    }

    // ======================= 二重の記録・送り直し・無効 =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    [Trait("Hazard", "HZ-501")]
    public async Task SC1_a_specimen_already_collected_or_not_in_the_order_refuses_the_whole_request()
    {
        var x = await ScSetupAsync();
        await CollectOkAsync(x.Nurse, x.O1, [Blood]);
        // 血液は採取済み。尿と一緒に送っても、尿も記録しない（全部か無しか）
        await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse2, x.O1.Id, CollectBody(x.O1, x.E1, Blood, UrineSpecimen)), HttpStatusCode.Conflict, "specimen-already-collected");
        await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse2, x.O1.Id, CollectBody(x.O1, x.E1, UrineSpecimen, OtherSpecimen)), HttpStatusCode.BadRequest, "specimen-not-in-order");
        await CollectOkAsync(x.Nurse2, x.O1, [UrineSpecimen]);
    }

    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC1_double_clicks_resends_and_two_nurses_at_once_record_a_specimen_only_once()
    {
        var x = await ScSetupAsync();
        var body = CollectBody(x.O1, x.E1, Blood);
        var sent = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => CollectAsync(x.Nurse, x.O1.Id, (JsonObject)body.DeepClone())));
        Assert.Equal(1, sent.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(2, sent.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(new ScRows(1, 0, 0), await ScRowsAsync(x));
        var id = LiveOf(await ListedOrderAsync(x.Nurse, x.O1), Blood)!;
        foreach (var r in sent) Assert.Equal(id, LiveOf((await JsonOf(r))!, Blood));
        Assert.Equal(1, await AuditCountAsync(x.S.Tenant, "lab_order.specimen_collected"));

        // 同じ requestId で中身が違えば断る。別の職員の同じ番号は別の操作
        foreach (var changed in new[] { With((JsonObject)body.DeepClone(), "specimens", Texts(UrineSpecimen)), With((JsonObject)body.DeepClone(), "specimens", Texts(Blood, UrineSpecimen)) })
            await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, x.O1.Id, changed), HttpStatusCode.Conflict, "request-id-reused");
        var second = await SecondVisitAsync(x, x.P1);
        await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, x.O1.Id, With((JsonObject)body.DeepClone(), "encounterId", second)), HttpStatusCode.Conflict, "request-id-reused");
        await CreatedJsonAsync(await CollectAsync(x.Nurse2, x.O1.Id, With((JsonObject)body.DeepClone(), "specimens", Texts(UrineSpecimen))));

        // 後から無効にされていても、遅れて届いた送り直しは 200 で、2つ目の採取を作らない
        await VoidOkAsync(x.Nurse2, x.O1, id);
        var late = await OkJsonAsync(await CollectAsync(x.Nurse, x.O1.Id, (JsonObject)body.DeepClone()));
        Assert.Null(LiveOf(late, Blood));
        Assert.Equal(new ScRows(2, 1, 0), await ScRowsAsync(x));

        // 2人の看護師が同じ検体を同時に記録する：1人だけが通る
        var both = await Task.WhenAll(CollectAsync(x.Nurse, x.O2.Id, CollectBody(x.O2, x.E2, Blood)), CollectAsync(x.Nurse2, x.O2.Id, CollectBody(x.O2, x.E2, Blood)));
        var refused = Assert.Single(both, r => r.StatusCode != HttpStatusCode.Created);
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "specimen-already-collected");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_specimen_collection WHERE lab_order_id = @o", ("o", Guid.Parse(x.O2.Id))));
    }

    /// <summary>無効：別の職員でも、翌日でも、取り消した指示でもでき、前の記録は理由つきで残り、その日のうちなら採り直せる（2.3・4.3）。</summary>
    [Theory]
    [Trait("Req", "REQ-411-1")]
    [InlineData("unusable")]
    [InlineData("record_error")]
    public async Task SC1_a_voided_collection_stays_readable_with_its_cause_and_reason_and_the_specimen_can_be_collected_again(string cause)
    {
        var x = await ScSetupAsync();
        var first = await CollectOneAsync(x.Nurse, x.O1);
        var row = await ScalarAdminAsync("SELECT to_jsonb(c)::text FROM orders.lab_specimen_collection c WHERE id = @c", ("c", Guid.Parse(first)));
        var body = VoidBody(x.O1, cause);
        var voided = await OkJsonAsync(await VoidAsync(x.Nurse2, first, body)); // 記録した職員でなくてよい
        Assert.Equal((Ordered, null), ((string)voided["progress"]!, LiveOf(voided, Blood)));
        var mark = Assert.Single(SpecimenOf(voided, Blood)["voids"]!.AsArray())!;
        Assert.Equal((first, cause, SecretReason, "架空 護", "架空 看子"),
            ((string)mark["collectionId"]!, (string)mark["cause"]!, (string)mark["reason"]!, (string)mark["voidedBy"]!["displayName"]!, (string)mark["collectedBy"]!["displayName"]!));
        Assert.Equal(row, await ScalarAdminAsync("SELECT to_jsonb(c)::text FROM orders.lab_specimen_collection c WHERE id = @c", ("c", Guid.Parse(first)))); // 前の記録は書き換わらない
        Assert.Equal(1, await CountAuditAsync(x.S.Tenant, "lab_order.specimen_collection_voided", x.P1, "succeeded"));

        // 送り直しは同じ結果。中身が違えば断る。もう無効なら断る
        await OkJsonAsync(await VoidAsync(x.Nurse2, first, (JsonObject)body.DeepClone()));
        await AssertNothingWrittenAsync(x, () => VoidAsync(x.Nurse2, first, With((JsonObject)body.DeepClone(), "reason", "別の架空の理由")), HttpStatusCode.Conflict, "request-id-reused");
        await AssertNothingWrittenAsync(x, () => VoidAsync(x.Nurse2, first, With((JsonObject)body.DeepClone(), "cause", cause == "unusable" ? "record_error" : "unusable")), HttpStatusCode.Conflict, "request-id-reused");
        await AssertNothingWrittenAsync(x, () => VoidAsync(x.Nurse, first, VoidBody(x.O1, cause)), HttpStatusCode.Conflict, "collection-already-voided");

        var second = await CollectOneAsync(x.Nurse, x.O1);
        Assert.NotEqual(first, second);
        Assert.Equal((short)2, await ScalarAdminAsync("SELECT attempt_no FROM orders.lab_specimen_collection WHERE id = @c", ("c", Guid.Parse(second))));
        var listed = SpecimenOf(await ListedOrderAsync(x.Nurse, x.O1), Blood);
        Assert.Equal((second, second), ((string)listed["collection"]!["collectionId"]!, (string)listed["latestCollectionId"]!));
        Assert.Equal(first, (string)Assert.Single(listed["voids"]!.AsArray())!["collectionId"]!);

        // 翌日、取り消した指示でも、残った採取を無効にできる。監査とログに理由は出ない
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, x.O1.Id, x.P1, x.E1, x.O1.Version)).StatusCode);
        await AgeSpecimensAsync(x, 1);
        await VoidOkAsync(x.Nurse, x.O1, second, cause);
        Assert.False(await AuditRowsContainAsync(x.S.Tenant, SecretReason));
        AssertLogsDoNotContain(SecretReason, x.O1.Number, "架空　太郎", "HbA1c");
    }

    // ======================= SC-18：入力 =======================

    [Fact]
    [Trait("Req", "REQ-411-1")]
    public async Task SC18_malformed_collections_and_voids_are_400_and_write_nothing()
    {
        var x = await ScSetupAsync();
        JsonObject Collect() => CollectBody(x.O1, x.E1, Blood);
        JsonObject Extra(JsonObject body)
        {
            body["collectedAt"] = "2026-01-01T00:00:00+09:00"; // 知らない項目。採取の日時は入れられない
            return body;
        }

        JsonObject Without(JsonObject body, string field)
        {
            Assert.True(body.Remove(field));
            return body;
        }

        foreach (var body in new[]
                 {
                     With(Collect(), "specimens", Texts()), With(Collect(), "specimens", Texts(Blood, Blood)), With(Collect(), "specimens", Texts("serum")), With(Collect(), "specimens", Texts("BLOOD")),
                     With(Collect(), "specimens", null), With(Collect(), "specimens", new JsonArray((JsonNode?)null)), With(Collect(), "orderNumber", null), With(Collect(), "patientId", "x"),
                     Without(Collect(), "requestId"), Without(Collect(), "expectedVersionId"), Extra(Collect()), With(Collect(), "accessReason", "curiosity"),
                 })
            await AssertNothingWrittenAsync(x, () => CollectAsync(x.Nurse, x.O1.Id, body), HttpStatusCode.BadRequest, []);

        var collection = await CollectOneAsync(x.Nurse, x.O1);
        JsonObject Void() => VoidBody(x.O1, "unusable");
        foreach (var body in new[]
                 {
                     With(Void(), "cause", "patient_mixup"), // 取り違えは別の口（4.3.2）。ここで受けると、結果を止める行が残らない
                     With(Void(), "cause", "other"), With(Void(), "cause", null), With(Void(), "reason", null), With(Void(), "reason", ""), With(Void(), "reason", " 　 "),
                     With(Void(), "reason", new string('あ', 501)), Without(Void(), "requestId"), Extra(Void()),
                 })
            await AssertNothingWrittenAsync(x, () => VoidAsync(x.Nurse, collection, body), HttpStatusCode.BadRequest, []);
        await OkJsonAsync(await VoidAsync(x.Nurse, collection, With(Void(), "reason", new string('あ', 500)))); // 対照：500字は通る
    }
}
