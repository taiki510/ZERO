using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 「栄養指導の記録あり（未読）」（#538、NG-8。REQ-306 の3、REQ-412 の3）の受入試験。実装より先に qa が書いた。
/// 設計：docs/specs/nutrition-records.md の 3.5・5.4・6.6・6.7・7.3・7.5、ADR-0053 の決定4。
/// 状態（依頼した医師ごと）：unread・unread_corrected・read・voided_unacknowledged・voided。
/// </summary>
public sealed class Issue538NutritionReadMarksTests : Issue538NutritionRecordTestBase
{
    private static async Task<string?> StateInRequestListAsync(Browser physician, string encounterId, string requestId, string recordId)
    {
        var row = await PhysicianRequestRowAsync(physician, encounterId, requestId);
        Assert.NotNull(row);
        var item = row!["records"]!["finalized"]!.AsArray().FirstOrDefault(r => (string?)r!["recordId"] == recordId);
        return (string?)item?["readStateForViewer"];
    }

    [Fact]
    [Trait("Req", "REQ-306-3")]
    [Trait("Req", "REQ-412-3")]
    [Trait("Case", "CASE-01-R8")]
    public async Task NG8_a_finalized_record_is_unread_only_for_the_requesting_physician_then_read_then_unread_corrected_after_a_correction_then_read_again()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (draftOnly, _) = await CreateNgOkAsync(c.Dietitian2, c.E1, c.P1, requestId);
        Assert.Null(UnreadRow(await UnreadItemsAsync(c.S.Physician), draftOnly)); // 下書きだけの記録は出ない

        var (recordId, v1) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId);

        // 依頼した医師だけの未読（unread）。ほかの医師・看護師・管理栄養士の一覧には出ない
        var row = UnreadRow(await UnreadItemsAsync(c.S.Physician), recordId)!;
        Assert.NotNull(row);
        Assert.Equal("unread", (string)row["state"]!);
        Assert.Equal(v1, (string)row["versionId"]!);
        Assert.Equal(1, (int)row["versionNumber"]!);
        Assert.Equal(requestId, (string)row["nutritionRequestId"]!);
        Assert.Equal(c.DietitianStaff.StaffId.ToString(), (string)row["author"]!["staffId"]!);
        Assert.Equal(30, (int)row["guidanceMinutes"]!);
        Assert.Null(row["subjective"]); // 4欄は返さない
        foreach (var other in new[] { c.Physician2, c.Nurse, c.Dietitian })
            Assert.Null(UnreadRow(await UnreadItemsAsync(other), recordId));
        // 医師の依頼の一覧の行にも出る（7.5）
        Assert.Equal("unread", await StateInRequestListAsync(c.S.Physician, c.E1, requestId, recordId));
        Assert.Null(await StateInRequestListAsync(c.Physician2, c.E1, requestId, recordId)); // 依頼した医師でなければ null

        // 「読んだ」で一覧から消え read
        var read = await OkJsonAsync(await MarkReadAsync(c.S.Physician, recordId, c.P1, v1));
        Assert.Equal("read", (string)read["state"]!);
        Assert.Null(UnreadRow(await UnreadItemsAsync(c.S.Physician), recordId));
        Assert.Equal("read", await StateInRequestListAsync(c.S.Physician, c.E1, requestId, recordId));

        // 訂正（版2）の確定で unread_corrected で戻る。版1の ID の「読んだ」は 409 version-not-latest
        var v2 = await CorrectNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, v1);
        row = UnreadRow(await UnreadItemsAsync(c.S.Physician), recordId)!;
        Assert.Equal("unread_corrected", (string)row["state"]!);
        Assert.Equal(v2, (string)row["versionId"]!);
        Assert.Equal("unread_corrected", await StateInRequestListAsync(c.S.Physician, c.E1, requestId, recordId));
        var readsBefore = await CountReadsAsync(c.S.Tenant);
        var stale = await MarkReadAsync(c.S.Physician, recordId, c.P1, v1);
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "version-not-latest");
        Assert.Equal(readsBefore, await CountReadsAsync(c.S.Tenant));

        // 版2を読むと消える
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(c.S.Physician, recordId, c.P1, v2)).StatusCode);
        Assert.Null(UnreadRow(await UnreadItemsAsync(c.S.Physician), recordId));
        // 版の読みに readStateForViewer が出る（7.4）
        var versions = await OkJsonAsync(await VersionsOfAsync(c.S.Physician, recordId));
        Assert.Equal("read", (string)versions["readStateForViewer"]!);
    }

    [Fact]
    [Trait("Req", "REQ-412-3")]
    public async Task NG8_a_record_voided_after_reading_is_voided_unacknowledged_until_acknowledged_and_one_voided_before_reading_never_appears()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (readFirst, readVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId);
        var second = await SameDayEncounterAsync(c.S, c.P1);
        var (unreadVoided, unreadVersion) = await FinalizedNgAsync(c.Dietitian, second, c.P1, requestId);

        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(c.S.Physician, readFirst, c.P1, readVersion)).StatusCode);
        // 取消の確かめは取消の前なら 409 record-not-voided
        await AssertProblemAsync(await AckVoidAsync(c.S.Physician, readFirst, c.P1), HttpStatusCode.Conflict, "record-not-voided");
        await VoidNgOkAsync(c.Dietitian, readFirst, c.P1, c.E1, readVersion);
        await VoidNgOkAsync(c.Dietitian, unreadVoided, c.P1, second, unreadVersion);

        var items = await UnreadItemsAsync(c.S.Physician);
        var row = UnreadRow(items, readFirst)!;
        Assert.Equal("voided_unacknowledged", (string)row["state"]!);
        Assert.NotNull(row["voidedAt"]);
        Assert.Null(UnreadRow(items, unreadVoided)); // 読む前に取消されたものは出ない（voided）

        // 取消した記録の「読んだ」は 409 record-voided
        await AssertProblemAsync(await MarkReadAsync(c.S.Physician, readFirst, c.P1, readVersion), HttpStatusCode.Conflict, "record-voided");
        // 読む前に取消された記録の取消の確かめは 409 nothing-to-acknowledge
        await AssertProblemAsync(await AckVoidAsync(c.S.Physician, unreadVoided, c.P1), HttpStatusCode.Conflict, "nothing-to-acknowledge");
        Assert.Equal(0, await CountVoidAcksAsync(c.S.Tenant));

        Assert.Equal(HttpStatusCode.OK, (await AckVoidAsync(c.S.Physician, readFirst, c.P1)).StatusCode);
        Assert.Null(UnreadRow(await UnreadItemsAsync(c.S.Physician), readFirst));
        Assert.Equal(HttpStatusCode.OK, (await AckVoidAsync(c.S.Physician, readFirst, c.P1)).StatusCode); // もう一度は 200（行を足さない）
        Assert.Equal(1, await CountVoidAcksAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Req", "REQ-701")]
    public async Task NG8_a_physician_who_did_not_request_cannot_mark_read_or_acknowledge_and_no_row_is_added()
    {
        var c = await NgSetUpAsync();
        var (requestId, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (recordId, versionId) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, requestId);
        var denials = await DenialsOfAsync(c.S.Tenant);

        await AssertProblemAsync(await MarkReadAsync(c.Physician2, recordId, c.P1, versionId), HttpStatusCode.Forbidden, "not-requesting-physician");
        Assert.True(await DenialsOfAsync(c.S.Tenant) > denials);
        Assert.Equal(HttpStatusCode.Forbidden, (await MarkReadAsync(c.Nurse, recordId, c.P1, versionId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MarkReadAsync(c.Dietitian, recordId, c.P1, versionId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MarkReadAsync(c.S.Clerk, recordId, c.P1, versionId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UnreadAsync(c.S.Clerk)).StatusCode);
        Assert.Equal(0, await CountReadsAsync(c.S.Tenant));
        Assert.Equal("unread", (string)UnreadRow(await UnreadItemsAsync(c.S.Physician), recordId)!["state"]!);
    }

    /// <summary>
    /// 未読の一覧の患者の識別（HZ-010、lessons.md「受入テスト」の(8)。管理栄養士の一覧の NR3_HZ010 と同じ形）：患者番号・氏名・生年月日・性別の4項目がすべて違う
    /// P1・P1'（読みの同じ組も入れる）の両方に、医師Aの依頼に結び付いた確定した記録を作り、片方の氏名・生年月日を訂正して患者の版をずらした後に、
    /// 未読の一覧の各行の患者番号・氏名・生年月日・性別が、その行の recordId の記録の患者の今の版のものであること。
    /// 行の順と患者の組を取り違えた誤り（別の行の記録の患者から引く）と、患者の古い版を出す誤り（確定した時点の患者の版から引く。b は確定の後に訂正する）で落ちる。
    /// 記録の患者と依頼の患者は照合で必ず同じなので、設計メモ 11.1 の「わざと壊す確かめ」の「依頼の受付の患者から引く」誤りは、この試験では見分けられない。
    /// #888 の臨床安全の推奨（#538 への申し送り）のとおり、落ちる変異は上の2つに替える（PR #926 の本文に書いた）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG8_HZ010_every_unread_row_carries_the_number_name_birth_date_and_sex_of_its_own_records_patient_after_a_correction()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = (await StaffOfAsync(s.Tenant, Role.Dietitian, 60)).Browser;
        static JsonObject Body(string name, string kana, string birth, string sex) => new()
        {
            ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birth, ["sex"] = sex, ["duplicateDecision"] = null,
        };

        var a = await RegisterOkAsync(s.Clerk, Body("架空　花子", "カクウ　ハナコ", "1962-03-03", "female"));
        var b = await RegisterOkAsync(s.Clerk, Body("架空　次郎", "カクウ　ジロウ", "1975-07-07", "male"));
        var same = await RegisterOkAsync(s.Clerk, Body("架空　花子", "カクウ　ハナコ", "1990-10-10", "male")); // a と同じ読み
        Assert.Equal(3, new[] { a.Number, b.Number, same.Number }.Distinct().Count());
        var records = new Dictionary<string, Registered>();
        foreach (var patient in new[] { b, a, same })
        {
            var e = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
            var (request, _) = await AcceptedNrAsync(s.Physician, dietitian, patient.Id, e);
            var (recordId, _) = await FinalizedNgAsync(dietitian, e, patient.Id, request);
            records[recordId] = patient;
        }

        var opened = await OpenAsync(s.Clerk, b.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(s.Clerk, b.Id, opened, name: "架空　三郎", nameKana: "カクウ　サブロウ", birthDate: "1975-07-08", reason: "試験：訂正")).StatusCode);
        var current = new Dictionary<string, (string Number, string Name, string Birth, string Sex)>
        {
            [a.Id] = (a.Number, "架空　花子", "1962-03-03", "female"),
            [b.Id] = (b.Number, "架空　三郎", "1975-07-08", "male"),
            [same.Id] = (same.Number, "架空　花子", "1990-10-10", "male"),
        };

        var items = await UnreadItemsAsync(s.Physician);
        Assert.Equal(3, items.Count);
        // P1・P1'（同じ読みの a と same）と b の3つの記録の行が、どれも一覧に出る（#888 の臨床安全の推奨。1行に寄せる・片方を落とす誤りで落ちる）
        foreach (var (recordId, owner) in records)
            Assert.True(UnreadRow(items, recordId) is not null, $"{recordId}（患者 {owner.Number}）の行が未読の一覧にない");
        foreach (var (recordId, owner) in records)
        {
            var patient = UnreadRow(items, recordId)!["patient"]!;
            var (number, name, birth, sex) = current[owner.Id];
            Assert.True(owner.Id == (string?)patient["patientId"], $"{recordId}：行の患者IDが記録の患者でない");
            Assert.True(number == (string?)patient["patientNumber"], $"{recordId}：患者番号が違う");
            Assert.True(name == (string?)patient["name"], $"{recordId}：氏名が今の版でない（{(string?)patient["name"]}）");
            Assert.True(birth == (string?)patient["birthDate"], $"{recordId}：生年月日が違う");
            Assert.True(sex == (string?)patient["sex"], $"{recordId}：性別が違う");
        }
    }
}
