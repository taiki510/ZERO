using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>
/// 受付の保険の選択（#530、リスクA。設計メモ docs/specs/reception-insurance.md 6.1・7・9節、11.1節）の受入試験。実装より先に qa が書いた。
/// 実装前なので Status=Pending（CI の対象から外すかどうかは PM が決める）。
/// </summary>
[Trait("Issue", "530")]
[Trait("Status", "Pending")]
public sealed class Issue530SelectionTests : Issue530Base
{
    private static async Task<(Ins Medical, Ins Pub1, Ins Pub2)> ThreeAsync(Ctx c)
    {
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3, "2026-04-01"));
        var p1 = await RecordInsAsync(c.S.Clerk, c.PatientId, PublicBody(4));
        var p2 = await RecordInsAsync(c.S.Clerk, c.PatientId, PublicBody(5));
        return (m, p1, p2);
    }

    // ---- REQ-103 の3：選ぶ・選び直す・外す ----

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_主保険1つと公費2つを選ぶと位置0_1_2で残り選び直すと前の選択が残る()
    {
        var c = await NewCtxAsync();
        var (m, p1, p2) = await ThreeAsync(c);

        var first = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId, [p1.VersionId, p2.VersionId]));
        Assert.Equal(1, (int)first["sequence"]!);
        var members = first["members"]!.AsArray();
        Assert.Equal([0, 1, 2], members.Select(x => (int)x!["position"]!).ToArray());
        Assert.Equal(["medical", "public_expense", "public_expense"], members.Select(x => (string)x!["kind"]!).ToArray());
        Assert.Equal([m.InsuranceId, p1.InsuranceId, p2.InsuranceId], members.Select(x => (string)x!["insuranceId"]!).ToArray());
        Assert.Equal(c.S.ClerkStaffId.ToString(), (string)first["selectedBy"]!["staffId"]!);

        // 選び直す（公費を1つにする）。前の選択は残り、今の選択は新しい組
        var second = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId, [p2.VersionId], expected: (string)first["selectionId"]!));
        Assert.Equal(2, (int)second["sequence"]!);
        Assert.Equal(2, await SelectionsAsync(c));
        Assert.Equal(3 + 2, await MembersAsync(c));
        var now = await GetEncounterAsync(c.S.Clerk, c.EncounterId);
        Assert.Equal((string)second["selectionId"]!, (string)now["insuranceSelection"]!["selectionId"]!);
        Assert.Equal(2, now["insuranceSelection"]!["members"]!.AsArray().Count);
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_空の組で選んだ保険を外せて公費だけの組も選べる()
    {
        var c = await NewCtxAsync();
        var (m, p1, _) = await ThreeAsync(c);
        var a = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId, [p1.VersionId]));
        var empty = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, null, [], expected: (string)a["selectionId"]!));
        Assert.Empty(empty["members"]!.AsArray());
        var list = await GetListAsync(c);
        Assert.False((bool)RowOf(list, c.EncounterId)!["insuranceSelected"]!);

        var pubOnly = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, null, [p1.VersionId], expected: (string)empty["selectionId"]!));
        Assert.Equal([1], pubOnly["members"]!.AsArray().Select(x => (int)x!["position"]!).ToArray());
        Assert.Equal(3, await SelectionsAsync(c));
    }

    private static async Task<JsonNode> GetListAsync(Ctx c)
    {
        var r = await c.S.Clerk.GetAsync($"{Enc}?serviceDate={Iso(c.ServiceDate)}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await JsonOf(r))!;
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_応答と監査に保険者番号などの中身が出ない()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var r = await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId));
        var text = await BodyTextAsync(r);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.DoesNotContain("06000003", text, StringComparison.Ordinal);
        Assert.DoesNotContain("カクウ", text, StringComparison.Ordinal);
        Assert.False(await AuditRowsContainAsync(c.S.Tenant, "06000003"));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "success"));
    }

    // ---- 【患者の照合】HZ-143 ----

    [Theory]
    [Trait("Hazard", "HZ-143")]
    [InlineData("medical")]
    [InlineData("public")]
    public async Task Issue530_HZ_別の患者の保険の版を選ぶと409で選択が増えない(string slot)
    {
        var c = await NewCtxAsync();
        var (other, _) = await AddPatientWithEncounterAsync(c, 2);
        var mine = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var theirsMedical = await RecordInsAsync(c.S.Clerk, other, MedicalBody(6));
        var theirsPublic = await RecordInsAsync(c.S.Clerk, other, PublicBody(7));
        var before = await WrittenAsync(c);
        var denialsBefore = await DenialRowsAsync(c);

        var body = slot == "medical"
            ? SelBody(c.PatientId, theirsMedical.VersionId)
            : SelBody(c.PatientId, mine.VersionId, [theirsPublic.VersionId]);
        var r = await SelectAsync(c.S.Clerk, c, body);
        await AssertProblemIsAsync(r, HttpStatusCode.Conflict, "insurance-not-available");

        var after = await WrittenAsync(c);
        Assert.Equal(before[..4], after[..4]); // 選択・中身・資格確認・患者の確かめは増えない
        Assert.Equal(denialsBefore + 1, await DenialRowsAsync(c)); // 拒否の記録が1件
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "denied")); // 患者は受付の患者
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", other));
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "success"));
    }

    [Fact]
    [Trait("Hazard", "HZ-143")]
    public async Task Issue530_HZ_ない版と別の患者の版と別の医療機関の版は応答が1バイトも違わない()
    {
        var c = await NewCtxAsync();
        var (other, _) = await AddPatientWithEncounterAsync(c, 2);
        var theirs = await RecordInsAsync(c.S.Clerk, other, MedicalBody(6));
        var tenant2 = await CreateTenantAsync("kakuu-530b", "架空第五三〇別クリニック");
        var (clerk2, _) = await LoginStaffAsync(tenant2, "test-user-21", "架空 事務二一", Role.Clerk);
        var p2 = await RegisterOkAsync(clerk2, Person(1));
        var foreign = await RecordInsAsync(clerk2, p2.Id, MedicalBody(8));

        var texts = new List<string>();
        foreach (var version in new[] { Guid.NewGuid().ToString(), theirs.VersionId, foreign.VersionId })
        {
            var r = await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, version));
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            texts.Add(await BodyTextAsync(r));
        }

        Assert.Single(texts.Distinct());
        Assert.Contains("insurance-not-available", texts[0], StringComparison.Ordinal);
        Assert.Equal(0, await SelectionsAsync(c));
        Assert.Equal(3, await DenialRowsAsync(c)); // 3回とも1件ずつ
    }

    [Fact]
    [Trait("Hazard", "HZ-143")]
    public async Task Issue530_HZ_本文の患者が受付と違うと409で何も書かず拒否の記録も残さない()
    {
        var c = await NewCtxAsync();
        var (other, _) = await AddPatientWithEncounterAsync(c, 2);
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var before = await WrittenAsync(c);
        var denials = await DenialRowsAsync(c);

        var r = await SelectAsync(c.S.Clerk, c, SelBody(other, m.VersionId)); // 別の患者の画面から送る
        await AssertProblemIsAsync(r, HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await WrittenAsync(c));
        Assert.Equal(denials, await DenialRowsAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task Issue530_REQ703_別の医療機関の職員からは404で何も書かれない()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var tenant2 = await CreateTenantAsync("kakuu-530b", "架空第五三〇別クリニック");
        var (clerk2, _) = await LoginStaffAsync(tenant2, "test-user-21", "架空 事務二一", Role.Clerk);
        var before = await WrittenAsync(c);

        Assert.Equal(HttpStatusCode.NotFound, (await SelectAsync(clerk2, c, SelBody(c.PatientId, m.VersionId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CheckAsync(clerk2, c, ChkBody(c.PatientId, "not_verified", targetKind: "medical"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clerk2.GetAsync($"{Enc}/{c.EncounterId}")).StatusCode);
        Assert.Equal(before, await WrittenAsync(c));
    }

    // ---- REQ-207 の2：期間外（止めない） ----

    [Fact]
    [Trait("Req", "REQ-207-2")]
    [Trait("Hazard", "HZ-144")]
    public async Task Issue530_REQ207_2_受付の診療日で期間外が出る()
    {
        var c = await NewCtxAsync();
        var d = c.ServiceDate;
        var cases = new (string Label, JsonObject Body, bool IsPublic, string Expected)[]
        {
            ("開始日の前日", MedicalBody(10, Iso(d.AddDays(1))), false, "not_yet_valid"),
            ("開始日", MedicalBody(11, Iso(d)), false, "within"),
            ("終了日", MedicalBody(12, "2026-01-01", Iso(d)), false, "within"),
            ("終了日の翌日", MedicalBody(13, "2026-01-01", Iso(d.AddDays(-1))), false, "expired"),
            ("期間の記録なし", PublicBody(14), true, "unspecified"),
        };
        string? current = null;
        foreach (var (label, body, isPublic, expected) in cases)
        {
            var ins = await RecordInsAsync(c.S.Clerk, c.PatientId, body);
            var request = isPublic ? SelBody(c.PatientId, null, [ins.VersionId], current) : SelBody(c.PatientId, ins.VersionId, null, current);
            var r = await SelectAsync(c.S.Clerk, c, request);
            Assert.True(r.StatusCode == HttpStatusCode.Created, $"{label}: 期間外でも選べる（止めない）。実際 {(int)r.StatusCode}");
            var j = (await JsonOf(r))!;
            Assert.Equal(expected, (string)j["members"]![0]!["validity"]!);
            current = (string)j["selectionId"]!;
        }
    }

    // ---- 版・件・種類の確かめ ----

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_古い版は409_insurance_version_staleで書かれない()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        await UpdateInsAsync(c.S.Clerk, c.PatientId, m, MedicalBody(3, "2026-05-01"));
        var before = await SelectionsAsync(c);
        await AssertProblemIsAsync(await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId)), HttpStatusCode.Conflict, "insurance-version-stale");
        Assert.Equal(before, await SelectionsAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_取り消した件は409_insurance_retractedで書かれない()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        await RetractInsAsync(c.S.Clerk, c.PatientId, m);
        await AssertProblemIsAsync(await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId)), HttpStatusCode.Conflict, "insurance-retracted");
        Assert.Equal(0, await SelectionsAsync(c));
    }

    [Theory]
    [InlineData("public-in-medical")]
    [InlineData("medical-in-public")]
    public async Task Issue530_REQ103_3_種類の取り違えは409_insurance_kind_mismatch(string which)
    {
        var c = await NewCtxAsync();
        var (m, p1, _) = await ThreeAsync(c);
        var body = which == "public-in-medical" ? SelBody(c.PatientId, p1.VersionId) : SelBody(c.PatientId, null, [m.VersionId]);
        await AssertProblemIsAsync(await SelectAsync(c.S.Clerk, c, body), HttpStatusCode.Conflict, "insurance-kind-mismatch");
        Assert.Equal(0, await SelectionsAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_公費5件と同じ版の重複は400で書かれない()
    {
        var c = await NewCtxAsync();
        var pubs = new List<Ins>();
        for (var i = 0; i < 5; i++) pubs.Add(await RecordInsAsync(c.S.Clerk, c.PatientId, PublicBody(20 + i)));
        Assert.Equal(HttpStatusCode.BadRequest, (await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, null, pubs.Select(p => p.VersionId).ToArray()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, null, [pubs[0].VersionId, pubs[0].VersionId]))).StatusCode);
        var four = await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, null, pubs.Take(4).Select(p => p.VersionId).ToArray()));
        Assert.Equal(HttpStatusCode.Created, four.StatusCode); // 4件は通る（境界）
        Assert.Equal(1, await SelectionsAsync(c));
    }

    // ---- 6.1節の8：辞書にない版は他の判定より先に409（PR #650 security の推奨） ----

    [Theory]
    [Trait("Hazard", "HZ-143")]
    [InlineData("stale")]
    [InlineData("retracted")]
    [InlineData("kind-mismatch")]
    public async Task Issue530_HZ_辞書にない版は古い版_取り消し_種類違いより先に409_insurance_not_available(string other)
    {
        var c = await NewCtxAsync();
        var (foreignPatient, _) = await AddPatientWithEncounterAsync(c, 2);
        var foreign = await RecordInsAsync(c.S.Clerk, foreignPatient, PublicBody(30));
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var pub = await RecordInsAsync(c.S.Clerk, c.PatientId, PublicBody(31));
        string medical;
        switch (other)
        {
            case "stale":
                await UpdateInsAsync(c.S.Clerk, c.PatientId, m, MedicalBody(3, "2026-05-01"));
                medical = m.VersionId; // 古い版
                break;
            case "retracted":
                await RetractInsAsync(c.S.Clerk, c.PatientId, m);
                medical = m.VersionId;
                break;
            default:
                medical = pub.VersionId; // 公費の版を主保険に入れる
                break;
        }

        var denials = await DenialRowsAsync(c);
        var r = await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, medical, [foreign.VersionId]));
        await AssertProblemIsAsync(r, HttpStatusCode.Conflict, "insurance-not-available");
        Assert.Equal(0, await SelectionsAsync(c));
        Assert.Equal(denials + 1, await DenialRowsAsync(c));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "denied"));
    }

    [Fact]
    [Trait("Hazard", "HZ-143")]
    public async Task Issue530_HZ_expectedSelectionIdの食い違いは辞書の確かめより先に409_insurance_selection_conflict()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var first = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId));
        var r = await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, Guid.NewGuid().ToString(), expected: null)); // 古い画面（今の選択を知らない）
        await AssertProblemIsAsync(r, HttpStatusCode.Conflict, "insurance-selection-conflict");
        Assert.Equal(1, await SelectionsAsync(c));
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "denied"));
        Assert.NotNull((string?)first["selectionId"]);
    }

    // ---- 同時・二重送信 ----

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_2つの端末が同じexpectedで選ぶと片方だけ201でもう片方は409()
    {
        var c = await NewCtxAsync();
        var (m, p1, _) = await ThreeAsync(c);
        var results = await Task.WhenAll(
            SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId)),
            SelectAsync(c.Nurse, c, SelBody(c.PatientId, null, [p1.VersionId])));
        var statuses = results.Select(r => r.StatusCode).OrderBy(s => (int)s).ToArray();
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], statuses);
        var loser = results.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemIsAsync(loser, HttpStatusCode.Conflict, "insurance-selection-conflict");
        Assert.Equal(1, await SelectionsAsync(c));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "success"));
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_同じrequestIdの同時送信で選択は1つで全部が同じ選択を返す()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var requestId = Guid.NewGuid();
        var rs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId, requestId: requestId))));
        Assert.All(rs, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{(int)r.StatusCode}"));
        var ids = new HashSet<string>();
        foreach (var r in rs) ids.Add((string)(await JsonOf(r))!["selectionId"]!);
        Assert.Single(ids);
        Assert.Equal(1, await SelectionsAsync(c));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "success"));
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_二重送信は200で同じ選択_中身や職員が違えば409_request_id_reused()
    {
        var c = await NewCtxAsync();
        var (m, p1, _) = await ThreeAsync(c);
        var requestId = Guid.NewGuid();
        var first = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId, requestId: requestId));
        var again = await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId, requestId: requestId));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((string)first["selectionId"]!, (string)(await JsonOf(again))!["selectionId"]!);
        Assert.Equal(1, await SelectionsAsync(c));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "success")); // 足さない

        await AssertProblemIsAsync(await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId, [p1.VersionId], requestId: requestId)),
            HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemIsAsync(await SelectAsync(c.Nurse, c, SelBody(c.PatientId, m.VersionId, requestId: requestId)),
            HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, await SelectionsAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_REQ103_3_取消の受付に選ぶと409_encounter_cancelledで選択の行は残る()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, c.EncounterId, c.PatientId, "間違えて作った")).StatusCode);
        var current = (string)(await GetEncounterAsync(c.S.Clerk, c.EncounterId))["insuranceSelection"]!["selectionId"]!;
        await AssertProblemIsAsync(await SelectAsync(c.S.Clerk, c, SelBody(c.PatientId, null, null, current)), HttpStatusCode.Conflict, "encounter-cancelled");
        Assert.Equal(1, await SelectionsAsync(c)); // 追記だけ。取消でも消えない
    }

    // ---- 権限（7.1節） ----

    [Theory]
    [InlineData("nurse")]
    [InlineData("physician")]
    [InlineData("clerk")]
    public async Task Issue530_REQ701_医事職員_看護師_医師は選べる(string who)
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var browser = who switch { "nurse" => c.Nurse, "physician" => c.Physician, _ => c.S.Clerk };
        Assert.Equal(HttpStatusCode.Created, (await SelectAsync(browser, c, SelBody(c.PatientId, m.VersionId))).StatusCode);
    }

    [Theory]
    [InlineData("dietitian")]
    [InlineData("admin")]
    public async Task Issue530_REQ701_管理栄養士と管理者は403で拒否の記録が1件残り何も書かれない(string who)
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var browser = who == "dietitian" ? c.Dietitian : c.Admin;
        var before = await WrittenAsync(c);
        var denials = await DenialRowsAsync(c);
        Assert.Equal(HttpStatusCode.Forbidden, (await SelectAsync(browser, c, SelBody(c.PatientId, m.VersionId))).StatusCode);
        Assert.Equal(before, await WrittenAsync(c));
        Assert.Equal(denials + 1, await DenialRowsAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task Issue530_REQ701_insurance_record_viewを持たない職員の403で拒否の記録が1件残る()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        await RemoveRoleFromOperationAsync(c, "insurance.record.view", "nurse"); // 推測 (1)
        var before = await WrittenAsync(c);
        var denials = await DenialRowsAsync(c);
        Assert.Equal(HttpStatusCode.Forbidden, (await SelectAsync(c.Nurse, c, SelBody(c.PatientId, m.VersionId))).StatusCode);
        Assert.Equal(before, await WrittenAsync(c));
        Assert.Equal(denials + 1, await DenialRowsAsync(c)); // 拒否の記録がちょうど1件（二重にも、0件にもならない）
    }

    // ---- 受付1件の応答：保険が直された・取り消された ----

    [Fact]
    [Trait("Hazard", "HZ-145")]
    public async Task Issue530_保険を直すと受付の選択が古い版と分かり取り消すと取り消しと分かる()
    {
        var c = await NewCtxAsync();
        var (m, p1, _) = await ThreeAsync(c);
        await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId, [p1.VersionId]));
        var before = (await GetEncounterAsync(c.S.Clerk, c.EncounterId))["insuranceSelection"]!["members"]!.AsArray();
        Assert.All(before, x => { Assert.True((bool)x!["isCurrentVersion"]!); Assert.False((bool)x["insuranceRetracted"]!); });

        await UpdateInsAsync(c.S.Clerk, c.PatientId, m, MedicalBody(3, "2026-06-01"));
        await RetractInsAsync(c.S.Clerk, c.PatientId, new Ins(p1.InsuranceId, p1.VersionId));
        var after = (await GetEncounterAsync(c.S.Clerk, c.EncounterId))["insuranceSelection"]!["members"]!.AsArray();
        var medical = after.Single(x => (int)x!["position"]! == 0)!;
        var pub = after.Single(x => (int)x!["position"]! == 1)!;
        Assert.False((bool)medical["isCurrentVersion"]!);
        Assert.True((bool)pub["insuranceRetracted"]!);
    }

    [Fact]
    [Trait("Req", "REQ-103-3")]
    public async Task Issue530_受付を作るだけでは保険は選ばれず_選ばれていない受付が一覧で分かる()
    {
        var c = await NewCtxAsync();
        var row = RowOf(await GetListAsync(c), c.EncounterId)!;
        Assert.False((bool)row["insuranceSelected"]!);
        Assert.Equal("none", (string)row["eligibility"]!);
        Assert.Null((await GetEncounterAsync(c.S.Clerk, c.EncounterId))["insuranceSelection"]);
    }
}
