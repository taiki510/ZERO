using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>
/// 受付ごとの資格確認の記録と、受付一覧のまとめ（#530、リスクA。設計メモ docs/specs/reception-insurance.md 6.2・6.3・6.4・7・9節、11.1節）の受入試験。
/// 実装より先に qa が書いた。実装前なので Status=Pending（CI の対象から外すかどうかは PM が決める）。
/// </summary>
[Trait("Issue", "530")]
public sealed class Issue530EligibilityTests : Issue530Base
{
    private static async Task<JsonNode> ListRowAsync(Ctx c)
    {
        var r = await c.S.Clerk.GetAsync($"{Enc}?serviceDate={Iso(c.ServiceDate)}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return RowOf((await JsonOf(r))!, c.EncounterId)!;
    }

    // ---- REQ-104 の1：記録する ----

    [Fact]
    [Trait("Req", "REQ-104-1")]
    public async Task Issue530_REQ104_1_確認した方法と保険と職員と日時が受付に残る()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var j = await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        Assert.Equal("verified", (string)j["outcome"]!);
        Assert.Equal("medical", (string)j["targetKind"]!); // 件の種類をサーバーが写す
        Assert.Equal(c.S.ClerkStaffId.ToString(), (string)j["checkedBy"]!["staffId"]!);
        Assert.Equal("架空 事務一", (string)j["checkedBy"]!["displayName"]!);
        var recorded = new DateTimeOffset((DateTime)(await ScalarAdminAsync("SELECT checked_at FROM reception.encounter_eligibility_check WHERE id = @i", ("i", Guid.Parse((string)j["checkId"]!))))!); // timestamptz は UTC の DateTime で読まれる
        Assert.InRange((DateTimeOffset.UtcNow - recorded).TotalMinutes, -1, 5); // サーバー（DB）の時刻。試験の固定の時計ではない
        Assert.Equal(c.S.ClerkStaffId, (Guid)(await ScalarAdminAsync("SELECT checked_by FROM reception.encounter_eligibility_check WHERE id = @i", ("i", Guid.Parse((string)j["checkId"]!))))!);
        var one = await GetEncounterAsync(c.S.Clerk, c.EncounterId);
        Assert.Single(one["eligibilityChecks"]!.AsArray());
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "reception.eligibility_checked", c.PatientId, "succeeded"));
    }

    [Fact]
    [Trait("Req", "REQ-104-1")]
    public async Task Issue530_REQ104_1_保険を持ってこなかった確認できなかったを種類つきで記録でき_受付は作れている()
    {
        var c = await NewCtxAsync();
        var j = await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "not_verified", targetKind: "public_expense"));
        Assert.Equal("public_expense", (string)j["targetKind"]!);
        Assert.Null(j["insuranceValidity"]);
        Assert.False((bool)j["insuranceVerificationRecorded"]!);
        Assert.Equal(0, await PatientVerificationsAsync(c));
        Assert.Equal("not_verified", (string)(await ListRowAsync(c))["eligibility"]!);
    }

    [Theory]
    [Trait("Req", "REQ-104-1")]
    [InlineData("verified-no-method")]
    [InlineData("verified-no-insurance")]
    [InlineData("unknown-method")]
    [InlineData("not-verified-no-target")]
    [InlineData("insurance-and-target")]
    [InlineData("unknown-outcome")]
    [InlineData("target-kind-unknown")]
    public async Task Issue530_REQ104_1_形の誤りは400で何も書かれない(string kind)
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var body = kind switch
        {
            "verified-no-method" => ChkBody(c.PatientId, "verified", null, m.InsuranceId),
            "verified-no-insurance" => ChkBody(c.PatientId, "verified", "online_qualification", null, "medical"),
            "unknown-method" => ChkBody(c.PatientId, "verified", "fax", m.InsuranceId),
            "not-verified-no-target" => ChkBody(c.PatientId, "not_verified"),
            "insurance-and-target" => ChkBody(c.PatientId, "not_verified", null, m.InsuranceId, "medical"), // 種類を2か所から受けない
            "unknown-outcome" => ChkBody(c.PatientId, "maybe", null, m.InsuranceId),
            _ => ChkBody(c.PatientId, "not_verified", null, null, "other"),
        };
        var before = await WrittenAsync(c);
        Assert.Equal(HttpStatusCode.BadRequest, (await CheckAsync(c.S.Clerk, c, body)).StatusCode);
        Assert.Equal(before, await WrittenAsync(c));
    }

    [Theory]
    [Trait("Req", "REQ-104-1")]
    [InlineData("online_qualification")]
    [InlineData("qualification_certificate")]
    [InlineData("insurance_card")]
    [InlineData("recipient_certificate")]
    [InlineData("other")]
    public async Task Issue530_REQ104_1_方法の符号はPatientsの確かめの方法と同じ5つが通る(string method)
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        Assert.Equal(method, (string)(await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", method, m.InsuranceId)))["method"]!);
    }

    // ---- 【患者の照合】HZ-143 ----

    [Fact]
    [Trait("Hazard", "HZ-143")]
    public async Task Issue530_HZ_別の患者の保険を確かめると409で行が増えない_ない件と別の医療機関の件と応答が同じ()
    {
        var c = await NewCtxAsync();
        var (other, _) = await AddPatientWithEncounterAsync(c, 2);
        var theirs = await RecordInsAsync(c.S.Clerk, other, MedicalBody(6));
        var tenant2 = await CreateTenantAsync("kakuu-530b", "架空第五三〇別クリニック");
        var (clerk2, _) = await LoginStaffAsync(tenant2, "test-user-21", "架空 事務二一", Role.Clerk);
        var foreign = await RecordInsAsync(clerk2, (await RegisterOkAsync(clerk2, Person(1))).Id, MedicalBody(8));
        var before = await WrittenAsync(c);

        var texts = new List<string>();
        foreach (var id in new[] { Guid.NewGuid().ToString(), theirs.InsuranceId, foreign.InsuranceId })
        {
            var r = await CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", id));
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            texts.Add(await BodyTextAsync(r));
        }

        Assert.Single(texts.Distinct());
        Assert.Contains("insurance-not-available", texts[0], StringComparison.Ordinal);
        var after = await WrittenAsync(c);
        Assert.Equal(before[..4], after[..4]);
        Assert.Equal(3, await DenialRowsAsync(c));
        Assert.Equal(3, await CountAuditAsync(c.S.Tenant, "reception.eligibility_checked", c.PatientId, "denied"));
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "reception.eligibility_checked", other));
    }

    [Fact]
    [Trait("Hazard", "HZ-143")]
    public async Task Issue530_HZ_本文の患者が受付と違う資格確認は409_record_context_mismatchで何も書かない()
    {
        var c = await NewCtxAsync();
        var (other, _) = await AddPatientWithEncounterAsync(c, 2);
        var before = await WrittenAsync(c);
        var denials = await DenialRowsAsync(c);
        await AssertProblemIsAsync(await CheckAsync(c.S.Clerk, c, ChkBody(other, "not_verified", targetKind: "medical")), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(before, await WrittenAsync(c));
        Assert.Equal(denials, await DenialRowsAsync(c));
    }

    // ---- 取り消し・期間外 ----

    [Fact]
    [Trait("Req", "REQ-207-3")]
    public async Task Issue530_REQ104_取り消した件のverifiedは409_insurance_retractedで_not_verifiedは通る()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        await RetractInsAsync(c.S.Clerk, c.PatientId, m);
        var before = await WrittenAsync(c);
        await AssertProblemIsAsync(await CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId)), HttpStatusCode.Conflict, "insurance-retracted");
        Assert.Equal(before, await WrittenAsync(c));
        Assert.Equal(HttpStatusCode.Created, (await CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "not_verified", null, m.InsuranceId))).StatusCode);
    }

    [Fact]
    [Trait("Hazard", "HZ-144")]
    public async Task Issue530_REQ207_2_期限切れの件を確認済みと記録すると期間外と返る()
    {
        var c = await NewCtxAsync();
        var expired = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3, "2026-01-01", Iso(c.ServiceDate.AddDays(-1))));
        var j = await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "insurance_card", expired.InsuranceId)); // 止めない
        Assert.Equal("expired", (string)j["insuranceValidity"]!);
        var ok = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(4, "2026-01-01"));
        Assert.Equal("within", (string)(await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "insurance_card", ok.InsuranceId)))["insuranceValidity"]!);
    }

    // ---- insurance.md 12節の4：権限と Patients の確かめの記録 ----

    [Fact]
    [Trait("Req", "REQ-207-3")]
    public async Task Issue530_医事職員の確認済みは受付の行とPatientsの確かめと監査が1行ずつ増えその行を指す()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var j = await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        Assert.True((bool)j["insuranceVerificationRecorded"]!);
        Assert.Equal(1, await ChecksAsync(c));
        Assert.Equal(1, await PatientVerificationsAsync(c));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "patient.insurance_verified", c.PatientId, "succeeded"));
        var pvId = (Guid)(await ScalarAdminAsync("SELECT id FROM patients.insurance_verification WHERE tenant_id = @t", ("t", c.S.Tenant.Id)))!;
        Assert.Equal(pvId, (Guid)(await ScalarAdminAsync("SELECT patient_verification_id FROM reception.encounter_eligibility_check WHERE id = @i", ("i", Guid.Parse((string)j["checkId"]!))))!);
        Assert.Equal(c.PatientId, ((Guid)(await ScalarAdminAsync("SELECT patient_id FROM patients.insurance_verification WHERE id = @i", ("i", pvId)))!).ToString()); // 口に渡す患者は受付の患者
    }

    [Theory]
    [InlineData("nurse")]
    [InlineData("physician")]
    public async Task Issue530_看護師と医師の確認済みは受付の行だけ増えPatientsの確かめも監査も増えない(string who)
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var browser = who == "nurse" ? c.Nurse : c.Physician;
        var j = await CheckOkAsync(browser, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        Assert.False((bool)j["insuranceVerificationRecorded"]!);
        Assert.Equal(1, await ChecksAsync(c));
        Assert.Equal(0, await PatientVerificationsAsync(c));
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "patient.insurance_verified", null));
        Assert.Null(await ScalarAdminAsync("SELECT patient_verification_id FROM reception.encounter_eligibility_check WHERE tenant_id = @t", ("t", c.S.Tenant.Id)));
        Assert.Equal("verified", (string)j["eligibility"]!); // 受付の記録は欠けない（REQ-104 の記録）
    }

    [Fact]
    [Trait("Req", "REQ-207-3")]
    public async Task Issue530_insurance_recordを設定で外した医事職員は受付の行だけ増える()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        await RemoveRoleFromOperationAsync(c, "insurance.record", "clerk"); // 推測 (1)
        var j = await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        Assert.False((bool)j["insuranceVerificationRecorded"]!);
        Assert.Equal(1, await ChecksAsync(c));
        Assert.Equal(0, await PatientVerificationsAsync(c));
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "patient.insurance_verified", null));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task Issue530_insurance_record_viewを設定で外した看護師の資格確認は403で拒否の記録が1件残る()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        await RemoveRoleFromOperationAsync(c, "insurance.record.view", "nurse"); // 推測 (1)
        var before = await WrittenAsync(c);
        var denials = await DenialRowsAsync(c);
        Assert.Equal(HttpStatusCode.Forbidden, (await CheckAsync(c.Nurse, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId))).StatusCode);
        Assert.Equal(before, await WrittenAsync(c));
        Assert.Equal(denials + 1, await DenialRowsAsync(c));
    }

    [Theory]
    [InlineData("dietitian")]
    [InlineData("admin")]
    public async Task Issue530_管理栄養士と管理者の資格確認は403で拒否の記録が1件残る(string who)
    {
        var c = await NewCtxAsync();
        var before = await WrittenAsync(c);
        var denials = await DenialRowsAsync(c);
        var browser = who == "dietitian" ? c.Dietitian : c.Admin;
        Assert.Equal(HttpStatusCode.Forbidden, (await CheckAsync(browser, c, ChkBody(c.PatientId, "not_verified", targetKind: "medical"))).StatusCode);
        Assert.Equal(before, await WrittenAsync(c));
        Assert.Equal(denials + 1, await DenialRowsAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-207-3")]
    public async Task Issue530_時計を固定しても医事職員のverifiedは201でPatientsの確かめの日は固定した日になる()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var j = await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId)); // FutureDate の 500 にならない
        Assert.True((bool)j["insuranceVerificationRecorded"]!);
        var day = (DateOnly)(await ScalarAdminAsync("SELECT verified_on FROM patients.insurance_verification WHERE tenant_id = @t", ("t", c.S.Tenant.Id)))!; // date は DateOnly で読まれる
        Assert.Equal(ServerClockTokyoToday(), day);
    }

    // ---- 二重送信・取消 ----

    [Fact]
    [Trait("Req", "REQ-104-1")]
    public async Task Issue530_資格確認の二重送信は200で同じ行_Patientsの確かめも1行のまま_中身が違えば409()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var requestId = Guid.NewGuid();
        var first = await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId, requestId: requestId));
        var again = await CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId, requestId: requestId));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((string)first["checkId"]!, (string)(await JsonOf(again))!["checkId"]!);
        Assert.Equal(1, await ChecksAsync(c));
        Assert.Equal(1, await PatientVerificationsAsync(c));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "reception.eligibility_checked", c.PatientId, "succeeded"));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "patient.insurance_verified", c.PatientId, "succeeded"));
        await AssertProblemIsAsync(await CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "insurance_card", m.InsuranceId, requestId: requestId)), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemIsAsync(await CheckAsync(c.Nurse, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId, requestId: requestId)), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(1, await ChecksAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-104-1")]
    public async Task Issue530_同じrequestIdの同時送信で行はPatientsの確かめとも1つ()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        var requestId = Guid.NewGuid();
        var rs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId, requestId: requestId))));
        Assert.All(rs, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{(int)r.StatusCode}"));
        Assert.Equal(1, await ChecksAsync(c));
        Assert.Equal(1, await PatientVerificationsAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-104-1")]
    public async Task Issue530_取消の受付に記録すると409_encounter_cancelledで何も増えない_診察の後には記録できる()
    {
        var c = await NewCtxAsync();
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(c.Physician, c.EncounterId, c.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "not_verified", targetKind: "medical"))).StatusCode); // 診察中でも記録できる
        var c2 = await AddPatientWithEncounterAsync(c, 2);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, c2.EncounterId, c2.PatientId, "間違えて作った")).StatusCode);
        var before = await WrittenAsync(c);
        var r = await c.S.Clerk.PostAsync(ChkPath(c2.EncounterId), ChkBody(c2.PatientId, "not_verified", targetKind: "medical"));
        await AssertProblemIsAsync(r, HttpStatusCode.Conflict, "encounter-cancelled");
        Assert.Equal(before, await WrittenAsync(c));
    }

    // ---- REQ-104 の2：一覧・受付1件 ----

    [Fact]
    [Trait("Req", "REQ-104-2")]
    public async Task Issue530_REQ104_2_確認できなかった受付が一覧で分かり_資格確認のない受付はnone()
    {
        var c = await NewCtxAsync();
        var (p2, e2) = await AddPatientWithEncounterAsync(c, 2);
        await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "not_verified", targetKind: "medical"));
        var list = await c.S.Clerk.GetAsync($"{Enc}?serviceDate={Iso(c.ServiceDate)}");
        var json = (await JsonOf(list))!;
        Assert.Equal("not_verified", (string)RowOf(json, c.EncounterId)!["eligibility"]!);
        Assert.Equal("none", (string)RowOf(json, e2)!["eligibility"]!);
        Assert.NotNull(p2);
    }

    [Fact]
    [Trait("Req", "REQ-104-2")]
    public async Task Issue530_REQ104_2_受付1件で設定でinsurance_record_viewを外した職員にはselectionとchecksがnullでeligibilityは返る()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, m.VersionId));
        await CheckOkAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        await RemoveRoleFromOperationAsync(c, "insurance.record.view", "nurse"); // 推測 (1)
        var j = await GetEncounterAsync(c.Nurse, c.EncounterId);
        Assert.Null(j["insuranceSelection"]);
        Assert.Null(j["eligibilityChecks"]);
        Assert.Equal("verified", (string)j["eligibility"]!);
    }

    // ---- 6.3節のまとめの規則の表（API を通した事例。保険は M・M2・A・B が主保険の別の件、P が公費） ----

    [Theory]
    [Trait("Hazard", "HZ-146")]
    [InlineData("1", "", "", null, "none")]
    [InlineData("2", "M:v,P:nv", "M,P", null, "not_verified")]
    [InlineData("3", "M:v,P:nv,P:v", "M,P", null, "verified")]
    [InlineData("4", "-P:nv,M:v", "M", null, "not_verified")]
    [InlineData("5", "-P:nv,M:v,P:v", "M,P", null, "verified")]
    [InlineData("6", "-M:nv,M:v", "M", null, "verified")]
    [InlineData("6b", "-M:nv,M:v", "", null, "verified")]
    [InlineData("7", "A:nv,B:v", "B", null, "verified")]
    [InlineData("7b", "A:nv,B:v", "", null, "not_verified")]
    [InlineData("8", "-M:nv,P:v", "M,P", null, "not_verified")]
    [InlineData("9", "-P:nv,P:v", "M,P", null, "incomplete")]
    [InlineData("10", "A:v", "M", null, "none")]
    [InlineData("11", "M:v", "M,P", null, "incomplete")]
    [InlineData("12", "M:v,M:nv", "M", null, "not_verified")]
    [InlineData("13", "M:v,-M:nv", "M", null, "not_verified")]
    [InlineData("14", "M:v", "M", "M2", "none")]
    public async Task Issue530_REQ104_2_まとめの規則_表の番号ごと(string no, string steps, string selection, string? reselect, string expected)
    {
        var c = await NewCtxAsync("kakuu-530-" + no.ToLowerInvariant());
        var keys = new Dictionary<string, Ins>
        {
            ["M"] = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3)),
            ["M2"] = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(40)),
            ["A"] = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(41)),
            ["B"] = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(42)),
            ["P"] = await RecordInsAsync(c.S.Clerk, c.PatientId, PublicBody(4)),
        };

        async Task<string?> SelectKeysAsync(string keyList, string? current)
        {
            var chosen = keyList.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var medical = chosen.Where(k => k != "P").Select(k => keys[k].VersionId).SingleOrDefault();
            var publics = chosen.Where(k => k == "P").Select(k => keys[k].VersionId).ToArray();
            var j = await SelectOkAsync(c.S.Clerk, c, SelBody(c.PatientId, medical, publics, current));
            return (string)j["selectionId"]!;
        }

        var selectionId = keyList(selection) is null ? null : await SelectKeysAsync(selection, null);
        foreach (var step in steps.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var (target, outcome) = (step.Split(':')[0], step.Split(':')[1]);
            var unmarked = target.StartsWith('-');
            var key = target.TrimStart('-');
            var method = outcome == "v" ? (key == "P" ? "recipient_certificate" : "online_qualification") : null;
            var kind = key == "P" ? "public_expense" : "medical";
            var body = unmarked
                ? ChkBody(c.PatientId, "not_verified", method, null, kind)
                : ChkBody(c.PatientId, outcome == "v" ? "verified" : "not_verified", method, keys[key].InsuranceId);
            await CheckOkAsync(c.S.Clerk, c, body);
        }

        if (reselect is not null) await SelectKeysAsync(reselect, selectionId);
        Assert.Equal(expected, (string)(await ListRowAsync(c))["eligibility"]!);
        Assert.Equal(expected, (string)(await GetEncounterAsync(c.S.Clerk, c.EncounterId))["eligibility"]!);
    }

    private static string? keyList(string selection) => selection.Length == 0 ? null : selection;
}
