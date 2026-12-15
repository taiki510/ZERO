using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.Patients.Insurance;

/// <summary>保険の記録の受入条件（REQ-207 の1・3・4・5、REQ-208 の5）と、版・二重送信・患者の照合・二重の記録・権限・監査・分離（insurance.md 10.2節）。</summary>
public sealed class Issue90InsuranceTests : Issue90InsuranceTestBase
{
    // ---- (a) 受入条件 ----

    [Fact]
    [Trait("Req", "REQ-207-1")]
    public async Task Issue90_REQ207_1_一人の患者に主保険2件と公費2件を有効期間つきで記録でき開始日が終了日より後なら400()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);

        // 全角数字・空白・ハイフンは整えて数字だけで保存する（4.2節の値の決まり）
        await RecordOkAsync(s.Clerk, pid, Medical(insurer: "０６０ ０００-０３", from: "2026-04-01", to: "2027-03-31"));
        await RecordOkAsync(s.Clerk, pid, Medical(insurer: NationalInsurerNumber(), symbol: null, number: "0042", branch: null, relationship: "dependent", from: null, to: null));
        await RecordOkAsync(s.Clerk, pid, Public(recipient: RecipientNumber(1), from: "2026-01-01"));
        await RecordOkAsync(s.Clerk, pid, Public(payer: PayerNumber(1), to: "2026-12-31"));

        var read = await ReadAsync(s.Clerk, pid);
        var list = read["insurances"]!.AsArray();
        Assert.Equal(["medical", "medical", "public_expense", "public_expense"], list.Select(i => (string)i!["kind"]!).ToArray());
        var first = list[0]!["currentVersion"]!;
        Assert.Equal("06000003", (string)first["insurerNumber"]!);
        Assert.Equal("2026-04-01", (string)first["validFrom"]!);
        Assert.Equal("2027-03-31", (string)first["validTo"]!);
        Assert.Null(list[1]!["currentVersion"]!["validFrom"]);
        Assert.Null(list[1]!["currentVersion"]!["validTo"]);
        Assert.Null(list[1]!["currentVersion"]!["insuredSymbol"]);
        Assert.Equal("0000001", (string)list[2]!["currentVersion"]!["recipientNumber"]!);
        Assert.Null(list[3]!["currentVersion"]!["validFrom"]);
        Assert.Equal("2026-12-31", (string)list[3]!["currentVersion"]!["validTo"]!);

        var reversed = await RecordAsync(s.Clerk, pid, Medical(insurer: InsurerNumber(9), from: "2026-05-01", to: "2026-04-30"));
        Assert.Equal(HttpStatusCode.BadRequest, reversed.StatusCode);
        Assert.Equal(4, (await ReadAsync(s.Clerk, pid))["insurances"]!.AsArray().Count);
    }

    [Theory]
    [Trait("Req", "REQ-207-1")]
    [InlineData("insurerNumber", "0600003")] // 7桁
    [InlineData("insurerNumber", "06000003\n")] // 改行つき
    [InlineData("insuredBranch", "1")]
    [InlineData("insuredRelationship", "self")]
    [InlineData("insuredNumber", "   ")]
    [InlineData("validFrom", "2026-02-30")] // 暦にない日
    [InlineData("payerNumber", "54000004")] // 主保険に公費の項目
    public async Task Issue90_REQ207_1_主保険の入力の誤りは400で何も書かず値を本文に写さない(string field, string value)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var body = Medical();
        body[field] = value;
        var r = await RecordAsync(s.Clerk, pid, body);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("06000003", text, StringComparison.Ordinal);
        Assert.Equal(new long[] { 0, 0, 0, 0 }, await InsuranceCountsAsync(tenant));
    }

    [Theory]
    [Trait("Req", "REQ-207-1")]
    [InlineData("payerNumber", "5400004")]
    [InlineData("recipientNumber", "000001")]
    [InlineData("insuredSymbol", "カクウ")] // 公費に主保険の項目
    public async Task Issue90_REQ207_1_公費の入力の誤りは400(string field, string value)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var body = Public();
        body[field] = value;
        Assert.Equal(HttpStatusCode.BadRequest, (await RecordAsync(s.Clerk, pid, body)).StatusCode);
        Assert.Equal(new long[] { 0, 0, 0, 0 }, await InsuranceCountsAsync(tenant));
    }

    [Fact]
    [Trait("Req", "REQ-207-3")]
    public async Task Issue90_REQ207_3_確かめを2回記録すると最後の確かめが新しい日と方法になり先の日は400で取り消した件は409()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var ins = await RecordOkAsync(s.Clerk, pid, Medical());

        Assert.Equal(HttpStatusCode.Created, (await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today.AddDays(-30)), "insurance_card")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await VerifyAsync(s.Clerk2, pid, ins.InsuranceId, Iso(Today), "online_qualification")).StatusCode);
        // 過去の日を後から記録しても、最後の確かめは最も新しい確かめた日
        Assert.Equal(HttpStatusCode.Created, (await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today.AddDays(-1)), "qualification_certificate")).StatusCode);

        var last = (await ReadAsync(s.Clerk, pid))["insurances"]![0]!["lastVerification"]!;
        Assert.Equal(Iso(Today), (string)last["verifiedOn"]!);
        Assert.Equal("online_qualification", (string)last["method"]!);
        Assert.Equal("架空 事務二", (string)last["recordedBy"]!["displayName"]!);

        Assert.Equal(HttpStatusCode.BadRequest, (await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today.AddDays(1)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today), method: "phone")).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk, pid, ins.InsuranceId, ins.VersionId)).StatusCode);
        await AssertProblemAsync(await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today)), HttpStatusCode.Conflict, "insurance-retracted");
        var history = (await ReadAsync(s.Clerk, pid, history: true))["insurances"]![0]!["history"]!["verifications"]!.AsArray();
        Assert.Equal(3, history.Count); // 取り消しの前に足した行は残る
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue90_REQ207_4_患者のモジュールの表と公開の型と応答に組合せ番号の項目がない()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await RecordOkAsync(s.Clerk, pid, Medical());
        var read = Text(await ReadAsync(s.Clerk, pid, history: true));
        Assert.DoesNotContain("combination", read, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM information_schema.columns WHERE table_schema = 'patients' AND column_name LIKE '%combination%'"));

        var publicTypes = typeof(IPatientInsuranceDirectory).Assembly.GetExportedTypes().Where(t => t.Name.Contains("Insurance", StringComparison.Ordinal));
        foreach (var type in publicTypes)
        {
            Assert.DoesNotContain(type.GetProperties(), p => p.Name.Contains("Combination", StringComparison.Ordinal));
        }
    }

    [Fact]
    [Trait("Req", "REQ-207-5")]
    public async Task Issue90_REQ207_5_直すと版が増え前の版の内容と職員と日時が履歴で読め取り消しも版として残る()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var ins = await RecordOkAsync(s.Clerk, pid, Medical(number: "1234"));

        var v2 = await UpdateOkAsync(s.Clerk2, pid, ins.InsuranceId, AsUpdate(Medical(number: "1235", to: "2026-11-30"), pid, ins.VersionId, "番号の打ち間違い"));

        var current = (await ReadAsync(s.Clerk, pid))["insurances"]![0]!["currentVersion"]!;
        Assert.Equal(2, (int)current["version"]!);
        Assert.Equal("updated", (string)current["changeKind"]!);
        Assert.Equal("1235", (string)current["insuredNumber"]!);
        Assert.Equal("番号の打ち間違い", (string)current["reason"]!);

        var history = (await ReadAsync(s.Clerk, pid, history: true))["insurances"]![0]!["history"]!["versions"]!.AsArray();
        Assert.Equal(2, history.Count);
        Assert.Equal(v2, (string)history[0]!["versionId"]!);
        Assert.Equal(["insuredNumber", "validTo"], history[0]!["changedFields"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal("1234", (string)history[1]!["insuredNumber"]!);
        Assert.Equal("架空 事務一", (string)history[1]!["recordedBy"]!["displayName"]!);
        Assert.NotNull(history[1]!["recordedAt"]);
        Assert.Empty(history[1]!["changedFields"]!.AsArray());

        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk, pid, ins.InsuranceId, v2, "二重に入れた")).StatusCode);
        Assert.Empty((await ReadAsync(s.Clerk, pid))["insurances"]!.AsArray());
        var after = (await ReadAsync(s.Clerk, pid, history: true))["insurances"]![0]!;
        Assert.Equal("retracted", (string)after["currentVersion"]!["status"]!);
        Assert.Equal("1235", (string)after["currentVersion"]!["insuredNumber"]!); // 取り消しの版も内容を写して持つ
        Assert.Equal(3, after["history"]!["versions"]!.AsArray().Count);

        await AssertProblemAsync(await UpdateAsync(s.Clerk, pid, ins.InsuranceId, AsUpdate(Medical(number: "9"), pid, (string)after["currentVersion"]!["versionId"]!)), HttpStatusCode.Conflict, "insurance-retracted");
    }

    [Fact]
    [Trait("Req", "REQ-208-5")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue90_REQ208_5_保険を直すと確かめ待ちに載り確かめ終えると消える()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var a = await RecordOkAsync(s.Clerk, pid, Medical());
        var b = await RecordOkAsync(s.Clerk, pid, Public());
        Assert.Equal(0, await ReviewCountAsync(s.Clerk)); // 新しく記録した件は出ない

        var va2 = await UpdateOkAsync(s.Clerk, pid, a.InsuranceId, AsUpdate(Medical(number: "5678"), pid, a.VersionId));
        var rb = await RetractAsync(s.Clerk, pid, b.InsuranceId, b.VersionId);
        var vb2 = (string)(await JsonOf(rb))!["version"]!["versionId"]!;

        Assert.Equal(2, await ReviewCountAsync(s.Clerk));
        var items = await ReviewItemsAsync(s.Doctor); // 医師は一覧を読める
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Equal("insurance", (string)i!["kind"]!));
        Assert.Equal(["updated", "retracted"], items.Select(i => (string)i!["changeKind"]!).ToArray());
        Assert.Equal(["insuredNumber"], items[0]!["changedFields"]!.AsArray().Select(x => (string)x!).ToArray());
        IdentifierNoise.AssertDoesNotContainOutsideIds("5678", Text(items), "確認の一覧"); // 一覧に番号を出さない（ID の GUID との偶然の一致は除く。#673）
        IdentifierNoise.AssertDoesNotContainOutsideIds(PayerNumber(), Text(items), "確認の一覧");

        Assert.Equal(HttpStatusCode.Forbidden, (await AckAsync(s.Doctor, pid, a.InsuranceId, va2)).StatusCode); // 医師は確かめ終われない
        await AssertProblemAsync(await AckAsync(s.Clerk, pid, a.InsuranceId, a.VersionId), HttpStatusCode.Conflict, "review-not-required");

        var ack = await AckAsync(s.Clerk, pid, a.InsuranceId, va2);
        Assert.Equal(HttpStatusCode.Created, ack.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AckAsync(s.Clerk2, pid, a.InsuranceId, va2)).StatusCode); // 二度目は既存の記録
        Assert.Equal(1, await ReviewCountAsync(s.Clerk));
        Assert.Equal(HttpStatusCode.Created, (await AckAsync(s.Clerk, pid, b.InsuranceId, vb2)).StatusCode);
        Assert.Equal(0, await ReviewCountAsync(s.Clerk));
        Assert.Empty(await ReviewItemsAsync(s.Clerk));

        var acked = (await ReadAsync(s.Clerk, pid))["insurances"]![0]!["currentVersion"]!["reviewAcknowledgement"]!;
        Assert.Equal("架空 事務一", (string)acked["acknowledgedBy"]!["displayName"]!);
    }

    // ---- (b) 版と二重送信 ----

    [Fact]
    [Trait("Req", "REQ-207-5")]
    public async Task Issue90_REQ207_5_古い版からの直しは409で同じ職員の同じ中身の送り直しは200で別の職員なら409()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var ins = await RecordOkAsync(s.Clerk, pid, Medical());
        var update = AsUpdate(Medical(number: "2222"), pid, ins.VersionId);

        var v2 = await UpdateOkAsync(s.Clerk, pid, ins.InsuranceId, update);
        var again = await UpdateAsync(s.Clerk, pid, ins.InsuranceId, update);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(v2, (string)(await JsonOf(again))!["version"]!["versionId"]!);
        await AssertProblemAsync(await UpdateAsync(s.Clerk2, pid, ins.InsuranceId, update), HttpStatusCode.Conflict, "version-conflict");
        await AssertProblemAsync(await UpdateAsync(s.Clerk, pid, ins.InsuranceId, AsUpdate(Medical(number: "3333"), pid, ins.VersionId)), HttpStatusCode.Conflict, "version-conflict");

        // 何も変わらない直しは版を足さない
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(s.Clerk, pid, ins.InsuranceId, AsUpdate(Medical(number: "2222"), pid, v2))).StatusCode);
        Assert.Equal(2L, await CountRowsAsync("patients.insurance_version", tenant));

        // 同時に直す2つの要求は片方だけ 201
        var both = await Task.WhenAll(
            UpdateAsync(s.Clerk, pid, ins.InsuranceId, AsUpdate(Medical(number: "4444"), pid, v2)),
            UpdateAsync(s.Clerk2, pid, ins.InsuranceId, AsUpdate(Medical(number: "5555"), pid, v2)));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(3L, await CountRowsAsync("patients.insurance_version", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-207-1")]
    public async Task Issue90_REQ207_1_同じrequestIdの記録は同じ中身なら200で中身を変えると409で件が増えない()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var other = await NewPatientAsync(s.Clerk, 2);
        var rid = Guid.NewGuid();
        var ins = await RecordOkAsync(s.Clerk, pid, Medical(), rid);

        var again = await RecordAsync(s.Clerk, pid, Medical(), rid);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(ins.InsuranceId, (string)(await JsonOf(again))!["insuranceId"]!);

        await AssertProblemAsync(await RecordAsync(s.Clerk, pid, Medical(number: "1239"), rid), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await RecordAsync(s.Clerk, pid, Medical(branch: null), rid), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await RecordAsync(s.Clerk2, pid, Medical(), rid), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await RecordAsync(s.Clerk, other, Medical(), rid), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(new long[] { 1, 1, 0, 0 }, await InsuranceCountsAsync(tenant));

        // 別の職員がその件を直した後でも、同じ中身の送り直しは版1と比べて 200
        await UpdateOkAsync(s.Clerk2, pid, ins.InsuranceId, AsUpdate(Medical(number: "7777"), pid, ins.VersionId));
        Assert.Equal(HttpStatusCode.OK, (await RecordAsync(s.Clerk, pid, Medical(), rid)).StatusCode);
        Assert.Equal(1L, await CountRowsAsync("patients.insurance", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-207-1")]
    public async Task Issue90_REQ207_1_同じrequestIdと同じ中身を同時に2つ送ると両方が同じ件を受け取り二重の記録にならない()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        for (var round = 0; round < 3; round++)
        {
            var rid = Guid.NewGuid();
            var content = Medical(insurer: InsurerNumber(round + 10));
            var both = await Task.WhenAll(RecordAsync(s.Clerk, pid, content, rid), RecordAsync(s.Clerk, pid, content, rid));
            var statuses = both.Select(r => r.StatusCode).Order().ToArray();
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], statuses);
            var ids = await Task.WhenAll(both.Select(async r => (string)(await JsonOf(r))!["insuranceId"]!));
            Assert.Equal(ids[0], ids[1]);
        }

        Assert.Equal(3L, await CountRowsAsync("patients.insurance", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-207-5")]
    public async Task Issue90_REQ207_5_取り消しの送り直しは200で取り消しの版が1つ別の職員なら409で理由が空なら400()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var ins = await RecordOkAsync(s.Clerk, pid, Medical());

        Assert.Equal(HttpStatusCode.BadRequest, (await RetractAsync(s.Clerk, pid, ins.InsuranceId, ins.VersionId, reason: "  ")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk, pid, ins.InsuranceId, ins.VersionId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RetractAsync(s.Clerk, pid, ins.InsuranceId, ins.VersionId)).StatusCode);
        await AssertProblemAsync(await RetractAsync(s.Clerk2, pid, ins.InsuranceId, ins.VersionId), HttpStatusCode.Conflict, "insurance-retracted");
        Assert.Equal(2L, await CountRowsAsync("patients.insurance_version", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-207-3")]
    public async Task Issue90_REQ207_3_確かめの同じrequestIdは同じ中身なら1行で日か方法を変えると409()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var ins = await RecordOkAsync(s.Clerk, pid, Medical());
        var rid = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Created, (await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today), requestId: rid)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today), requestId: rid)).StatusCode);
        await AssertProblemAsync(await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today.AddDays(-1)), requestId: rid), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today), method: "other", requestId: rid), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await VerifyAsync(s.Clerk2, pid, ins.InsuranceId, Iso(Today), requestId: rid), HttpStatusCode.Conflict, "request-id-reused");

        // 記録の後に別の職員が件を取り消しても、正しい送り直しは 200
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk2, pid, ins.InsuranceId, ins.VersionId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today), requestId: rid)).StatusCode);
        Assert.Equal(1L, await CountRowsAsync("patients.insurance_verification", tenant));
    }

    // ---- (c) 患者の照合（HZ-013） ----

    [Fact]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-013")]
    public async Task Issue90_HZ013_別の患者の本文で保険を記録すると409で何も書かない()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var ins = await RecordOkAsync(s.Clerk, a, Medical());
        var before = await InsuranceCountsAsync(tenant);

        await AssertProblemAsync(await RecordAsync(s.Clerk, a, Medical(insurer: InsurerNumber(5)), bodyPatientId: b), HttpStatusCode.Conflict, "patient-mismatch");
        var update = AsUpdate(Medical(number: "9999"), b, ins.VersionId);
        await AssertProblemAsync(await UpdateAsync(s.Clerk, a, ins.InsuranceId, update), HttpStatusCode.Conflict, "patient-mismatch");
        await AssertProblemAsync(await RetractAsync(s.Clerk, a, ins.InsuranceId, ins.VersionId, bodyPatientId: b), HttpStatusCode.Conflict, "patient-mismatch");
        await AssertProblemAsync(await VerifyAsync(s.Clerk, a, ins.InsuranceId, Iso(Today), bodyPatientId: b), HttpStatusCode.Conflict, "patient-mismatch");

        Assert.Equal(before, await InsuranceCountsAsync(tenant));
        Assert.Equal(1L, await CountAuditAsync(tenant, "patient.insurance_recorded", a, "denied"));
        Assert.Equal(1L, await CountAuditAsync(tenant, "patient.insurance_updated", a, "denied"));
        Assert.Equal(1L, await CountAuditAsync(tenant, "patient.insurance_retracted", a, "denied"));
        Assert.Equal(1L, await CountAuditAsync(tenant, "patient.insurance_verified", a, "denied"));
        Assert.Equal(0L, await CountAuditAsync(tenant, "patient.insurance_recorded", b));
    }

    [Fact]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-013")]
    public async Task Issue90_HZ013_別の患者の件や版をパスの患者で指すと404でどちらの患者の版も増えない()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var insA = await RecordOkAsync(s.Clerk, a, Medical());
        var insB = await RecordOkAsync(s.Clerk, b, Medical(insurer: InsurerNumber(4)));
        var vb2 = await UpdateOkAsync(s.Clerk, b, insB.InsuranceId, AsUpdate(Medical(insurer: InsurerNumber(4), number: "8888"), b, insB.VersionId));
        var before = await InsuranceCountsAsync(tenant);

        // B の件を A のパスで
        Assert.Equal(HttpStatusCode.NotFound, (await UpdateAsync(s.Clerk, a, insB.InsuranceId, AsUpdate(Medical(number: "1"), a, vb2))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RetractAsync(s.Clerk, a, insB.InsuranceId, vb2)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await VerifyAsync(s.Clerk, a, insB.InsuranceId, Iso(Today))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AckAsync(s.Clerk, a, insB.InsuranceId, vb2)).StatusCode);
        // A の件に、B の件の版を expectedVersionId・確かめ終わりの版として送る
        Assert.Equal(HttpStatusCode.NotFound, (await UpdateAsync(s.Clerk, a, insA.InsuranceId, AsUpdate(Medical(number: "1"), a, vb2))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RetractAsync(s.Clerk, a, insA.InsuranceId, vb2)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AckAsync(s.Clerk, a, insA.InsuranceId, vb2)).StatusCode);

        Assert.Equal(before, await InsuranceCountsAsync(tenant));
        Assert.Equal(1, await ReviewCountAsync(s.Clerk)); // B の直しの確かめ待ちは消えない
    }

    // ---- (d) 二重の記録 ----

    [Fact]
    [Trait("Req", "REQ-207-1")]
    public async Task Issue90_REQ207_1_同じ番号の有効な件は409で記号や受給者番号がなくても止まり取り消した件や別の患者なら記録できる()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var first = await RecordOkAsync(s.Clerk, a, Medical());

        var dup = await RecordAsync(s.Clerk, a, Medical(from: "2026-06-01"));
        await AssertProblemAsync(dup, HttpStatusCode.Conflict, "insurance-duplicate");
        var dupText = await dup.Content.ReadAsStringAsync(Ct);
        Assert.Contains(first.InsuranceId, dupText, StringComparison.Ordinal);
        Assert.DoesNotContain(InsurerNumber(), dupText, StringComparison.Ordinal);

        await RecordOkAsync(s.Clerk, a, Medical(insurer: NationalInsurerNumber(), symbol: null, branch: null));
        await AssertProblemAsync(await RecordAsync(s.Clerk, a, Medical(insurer: NationalInsurerNumber(), symbol: null, branch: null)), HttpStatusCode.Conflict, "insurance-duplicate");
        await RecordOkAsync(s.Clerk, a, Public());
        await AssertProblemAsync(await RecordAsync(s.Clerk, a, Public()), HttpStatusCode.Conflict, "insurance-duplicate");

        // 別の枝番は別の保険、別の患者は同じ番号でも記録できる
        await RecordOkAsync(s.Clerk, a, Medical(branch: "01"));
        await RecordOkAsync(s.Clerk, b, Medical());

        // 直して別の件と同じ番号にするのも 409
        var other = await RecordOkAsync(s.Clerk, a, Medical(insurer: InsurerNumber(7)));
        await AssertProblemAsync(await UpdateAsync(s.Clerk, a, other.InsuranceId, AsUpdate(Medical(), a, other.VersionId)), HttpStatusCode.Conflict, "insurance-duplicate");

        // 取り消した件と同じ番号は記録できる
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk, a, first.InsuranceId, first.VersionId)).StatusCode);
        await RecordOkAsync(s.Clerk, a, Medical());
        Assert.Equal(7L, await CountRowsAsync("patients.insurance", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-207-1")]
    public async Task Issue90_REQ207_1_同じ患者に同じ保険を同時に2つ送ると片方だけ201()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        for (var round = 0; round < 3; round++)
        {
            var content = Medical(insurer: InsurerNumber(20 + round));
            var both = await Task.WhenAll(RecordAsync(s.Clerk, pid, content), RecordAsync(s.Clerk2, pid, content));
            Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Created));
            Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        }

        Assert.Equal(3L, await CountRowsAsync("patients.insurance", tenant));
    }

    // ---- (e) 権限（REQ-701） ----

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task Issue90_REQ701_看護師と医師は書けず管理栄養士と管理者は読めない()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var admin = await LoginAsync(tenant, "test-adm-90", "架空 管理一", Role.Admin);
        var pid = await NewPatientAsync(s.Clerk, 1);
        var ins = await RecordOkAsync(s.Clerk, pid, Medical());
        var before = await InsuranceCountsAsync(tenant);

        foreach (var writer in new[] { s.Nurse, s.Doctor })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(writer, pid, Medical(insurer: InsurerNumber(3)))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await UpdateAsync(writer, pid, ins.InsuranceId, AsUpdate(Medical(number: "1"), pid, ins.VersionId))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await RetractAsync(writer, pid, ins.InsuranceId, ins.VersionId)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await VerifyAsync(writer, pid, ins.InsuranceId, Iso(Today))).StatusCode);
        }

        foreach (var reader in new[] { s.Dietitian, admin })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(Base(pid))).StatusCode);
        }

        await ReadAsync(s.Doctor, pid);
        await ReadAsync(s.Nurse, pid);
        Assert.Equal(before, await InsuranceCountsAsync(tenant));
    }

    // ---- (f) 監査とログ ----

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task Issue90_REQ704_書き込みごとに監査が1件で読むと閲覧が1件で番号と理由は監査にもログにも入らない()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        // 番号は ID（16進）や時刻（数字）に偶然現れない形にする（16進でない文字を含む。#628）
        const string number1 = "ZQ90N4321", number2 = "ZQ90N4322";
        var ins = await RecordOkAsync(s.Clerk, pid, Medical(symbol: "カクウ記号", number: number1));
        var v2 = await UpdateOkAsync(s.Clerk, pid, ins.InsuranceId, AsUpdate(Medical(symbol: "カクウ記号", number: number2), pid, ins.VersionId, "秘匿理由の直し"));
        Assert.Equal(HttpStatusCode.Created, (await VerifyAsync(s.Clerk, pid, ins.InsuranceId, Iso(Today))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await AckAsync(s.Clerk, pid, ins.InsuranceId, v2)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk, pid, ins.InsuranceId, v2, "秘匿理由の取消")).StatusCode);

        foreach (var action in new[] { "patient.insurance_recorded", "patient.insurance_updated", "patient.insurance_verified", "patient.insurance_review_acknowledged", "patient.insurance_retracted" })
        {
            Assert.Equal(1L, await CountAuditAsync(tenant, action, pid));
        }

        var viewedBefore = await CountAuditAsync(tenant, "patient.viewed", pid) + await CountAuditAsync(tenant, "patient.viewed_without_appointment", pid);
        await ReadAsync(s.Clerk, pid, history: true);
        var viewedAfter = await CountAuditAsync(tenant, "patient.viewed", pid) + await CountAuditAsync(tenant, "patient.viewed_without_appointment", pid);
        Assert.Equal(viewedBefore + 1, viewedAfter);
        Assert.True(await AuditRowsContainAsync(tenant, "patient_insurances"));

        foreach (var fragment in new[] { InsurerNumber(), "カクウ記号", number1, number2, "4321", "4322", "秘匿理由" })
        {
            Assert.False(await AuditRowsContainAsync(tenant, fragment), fragment);
        }

        AssertLogsDoNotContain(InsurerNumber(), "カクウ記号", number1, number2, "秘匿理由", pid);
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task Issue90_REQ704_閲覧の理由が要る設定では理由なしの読みは403で保険を返さない()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await RecordOkAsync(s.Clerk, pid, Medical());
        await EnableAccessReasonRequiredAsync(tenant);

        var r = await s.Clerk.GetAsync(Base(pid));
        await AssertProblemAsync(r, HttpStatusCode.Forbidden, "access-reason-required");
        Assert.DoesNotContain(InsurerNumber(), await r.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await s.Clerk.GetAsync(Base(pid) + "?accessReason=document_preparation")).StatusCode);
    }

    // ---- 分離（REQ-703、NFR-015 の1。10.4節） ----

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task Issue90_ISO_別の医療機関の利用者からは保険のどの口も存在しないときと同じ404で何も書かれず一覧にも出ない()
    {
        var (tenantA, a) = await SetUpStaffAsync("kakuu-90a", 0);
        var (tenantB, b) = await SetUpStaffAsync("kakuu-90b", 10);
        var pid = await NewPatientAsync(b.Clerk, 1);
        var ins = await RecordOkAsync(b.Clerk, pid, Medical());
        var v2 = await UpdateOkAsync(b.Clerk, pid, ins.InsuranceId, AsUpdate(Medical(number: "2468"), pid, ins.VersionId));
        var beforeB = await InsuranceCountsAsync(tenantB);
        var missing = Guid.NewGuid().ToString();

        async Task Same404(Func<string, Task<HttpResponseMessage>> call)
        {
            var real = await call(pid);
            var none = await call(missing);
            Assert.Equal(HttpStatusCode.NotFound, real.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
            var realText = await real.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("2468", realText, StringComparison.Ordinal);
        }

        await Same404(p => a.Clerk.GetAsync(Base(p) + "?include=history"));
        await Same404(p => RecordAsync(a.Clerk, p, Medical()));
        await Same404(p => UpdateAsync(a.Clerk, p, ins.InsuranceId, AsUpdate(Medical(number: "1"), p, v2)));
        await Same404(p => RetractAsync(a.Clerk, p, ins.InsuranceId, v2));
        await Same404(p => VerifyAsync(a.Clerk, p, ins.InsuranceId, Iso(Today)));
        await Same404(p => AckAsync(a.Clerk, p, ins.InsuranceId, v2));

        Assert.Equal(0, await ReviewCountAsync(a.Clerk));
        Assert.Empty(await ReviewItemsAsync(a.Clerk));
        Assert.Equal(1, await ReviewCountAsync(b.Clerk));
        Assert.Equal(beforeB, await InsuranceCountsAsync(tenantB));
        Assert.Equal(new long[] { 0, 0, 0, 0 }, await InsuranceCountsAsync(tenantA));

        // 公開の読みの口も、別の医療機関からは「ない」
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(TenantId.From(tenantA.Id), Ct);
        var directory = scope.ServiceProvider.GetRequiredService<IPatientInsuranceDirectory>();
        var patient = PatientId.From(Guid.Parse(pid));
        Assert.Empty(await directory.ListActiveAsync(patient, Ct));
        Assert.Null(await directory.GetAsync(patient, InsuranceId.From(Guid.Parse(ins.InsuranceId)), Ct));
        Assert.Null(await directory.GetVersionAsync(patient, InsuranceVersionId.From(Guid.Parse(v2)), Ct));
        Assert.Empty(await directory.CheckVersionsAsync(patient, [InsuranceVersionId.From(Guid.Parse(v2))], Ct));
    }

    // ---- (g) 公開の読みの口 ----

    [Fact]
    [Trait("Req", "REQ-207-1")]
    public async Task Issue90_公開の読みの口は患者と組で引き別の患者の件や版は無いと返す()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var insA = await RecordOkAsync(s.Clerk, a, Medical());
        var pubA = await RecordOkAsync(s.Clerk, a, Public(recipient: RecipientNumber(3)));
        var va2 = await UpdateOkAsync(s.Clerk, a, insA.InsuranceId, AsUpdate(Medical(to: "2026-12-31"), a, insA.VersionId));
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk, a, pubA.InsuranceId, pubA.VersionId)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await VerifyAsync(s.Clerk, a, insA.InsuranceId, Iso(Today), "insurance_card")).StatusCode);

        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(TenantId.From(tenant.Id), Ct);
        var directory = scope.ServiceProvider.GetRequiredService<IPatientInsuranceDirectory>();
        var pa = PatientId.From(Guid.Parse(a));
        var pb = PatientId.From(Guid.Parse(b));
        var idA = InsuranceId.From(Guid.Parse(insA.InsuranceId));

        var active = await directory.ListActiveAsync(pa, Ct);
        var only = Assert.Single(active);
        Assert.Equal(idA, only.InsuranceId);
        Assert.Equal(InsuranceKind.Medical, only.Kind);
        Assert.Equal("06000003", only.CurrentVersion.InsurerNumber!.Value.Value);
        Assert.Equal(new DateOnly(2026, 12, 31), only.CurrentVersion.ValidityPeriod.To);
        Assert.Equal(InsuranceVerificationMethod.InsuranceCard, only.LastVerification!.Method);

        Assert.NotNull(await directory.GetAsync(pa, idA, Ct));
        Assert.Null(await directory.GetAsync(pb, idA, Ct));
        Assert.True((await directory.GetAsync(pa, InsuranceId.From(Guid.Parse(pubA.InsuranceId)), Ct))!.CurrentVersion.Retracted);
        Assert.NotNull(await directory.GetVersionAsync(pa, InsuranceVersionId.From(Guid.Parse(insA.VersionId)), Ct));
        Assert.Null(await directory.GetVersionAsync(pb, InsuranceVersionId.From(Guid.Parse(insA.VersionId)), Ct));

        var v1 = InsuranceVersionId.From(Guid.Parse(insA.VersionId));
        var v2 = InsuranceVersionId.From(Guid.Parse(va2));
        var p1 = InsuranceVersionId.From(Guid.Parse(pubA.VersionId));
        var checks = await directory.CheckVersionsAsync(pa, [v1, v2, p1], Ct);
        Assert.False(checks[v1].IsCurrent);
        Assert.True(checks[v2].IsCurrent);
        Assert.False(checks[v2].InsuranceRetracted);
        Assert.True(checks[p1].InsuranceRetracted);
        Assert.Equal(InsuranceKind.PublicExpense, checks[p1].Kind);
        Assert.Empty(await directory.CheckVersionsAsync(pb, [v1, v2, p1], Ct));
    }

    // ---- DB の制約（10.3節） ----

    [Fact]
    [Trait("Req", "REQ-207-5")]
    public async Task Issue90_REQ207_5_DBの制約が種類に合わない列や前の版とのつながりの誤りや作成の版への確かめ終わりを拒む()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var other = await NewPatientAsync(s.Clerk, 2);
        var ins = await RecordOkAsync(s.Clerk, pid, Medical());
        var pub = await RecordOkAsync(s.Clerk, pid, Public());
        var t = tenant.Id;
        var i = Guid.Parse(ins.InsuranceId);
        var p = Guid.Parse(pid);
        var staff = Guid.NewGuid();

        async Task Rejected(string values, string state)
        {
            var ex = await AdminExecAsync(
                "INSERT INTO patients.insurance_version (id, tenant_id, patient_id, insurance_id, kind, version, change_kind, status, prev_version, prev_status, insurer_number, insured_symbol, insured_number, insured_branch, insured_relationship, payer_number, recipient_number, valid_from, valid_to, reason, recorded_by) VALUES " + values,
                ("t", t), ("i", i), ("p", p), ("o", Guid.Parse(other)), ("s", staff), ("pi", Guid.Parse(pub.InsuranceId)));
            Assert.True(ex is not null, values);
            Assert.Equal(state, ex!.SqlState);
        }

        const string Check = "23514";
        const string Fk = "23503";
        // 主保険に公費負担者番号
        await Rejected("(gen_random_uuid(), @t, @p, @i, 'medical', 2, 'updated', 'active', 1, 'active', '06000003', NULL, '1', NULL, 'insured', '54000004', NULL, NULL, NULL, NULL, @s)", Check);
        // 公費に記号
        await Rejected("(gen_random_uuid(), @t, @p, @pi, 'public_expense', 2, 'updated', 'active', 1, 'active', NULL, 'カクウ', NULL, NULL, NULL, '54000004', NULL, NULL, NULL, NULL, @s)", Check);
        // 前の状態が NULL の updated
        await Rejected("(gen_random_uuid(), @t, @p, @i, 'medical', 2, 'updated', 'active', 1, NULL, '06000003', NULL, '1', NULL, 'insured', NULL, NULL, NULL, NULL, NULL, @s)", Check);
        // 版の番号の飛び
        await Rejected("(gen_random_uuid(), @t, @p, @i, 'medical', 3, 'updated', 'active', 2, 'active', '06000003', NULL, '1', NULL, 'insured', NULL, NULL, NULL, NULL, NULL, @s)", Fk);
        // 件と違う患者・違う種類
        await Rejected("(gen_random_uuid(), @t, @o, @i, 'medical', 2, 'updated', 'active', 1, 'active', '06000003', NULL, '1', NULL, 'insured', NULL, NULL, NULL, NULL, NULL, @s)", Fk);
        await Rejected("(gen_random_uuid(), @t, @p, @i, 'public_expense', 2, 'updated', 'active', 1, 'active', NULL, NULL, NULL, NULL, NULL, '54000004', NULL, NULL, NULL, NULL, @s)", Fk);
        // 開始日 > 終了日、改行つきの番号、理由のない取り消し
        await Rejected("(gen_random_uuid(), @t, @p, @i, 'medical', 2, 'updated', 'active', 1, 'active', '06000003', NULL, '1', NULL, 'insured', NULL, NULL, '2026-05-01', '2026-04-01', NULL, @s)", Check);
        await Rejected("(gen_random_uuid(), @t, @p, @i, 'medical', 2, 'updated', 'active', 1, 'active', E'06000003\n', NULL, '1', NULL, 'insured', NULL, NULL, NULL, NULL, NULL, @s)", Check);
        await Rejected("(gen_random_uuid(), @t, @p, @i, 'medical', 2, 'retracted', 'retracted', 1, 'active', '06000003', NULL, '1', NULL, 'insured', NULL, NULL, NULL, NULL, NULL, @s)", Check);

        // 取り消した版の後の版
        Assert.Equal(HttpStatusCode.Created, (await RetractAsync(s.Clerk, pid, ins.InsuranceId, ins.VersionId)).StatusCode);
        await Rejected("(gen_random_uuid(), @t, @p, @i, 'medical', 3, 'updated', 'active', 2, 'retracted', '06000003', NULL, '1', NULL, 'insured', NULL, NULL, NULL, NULL, NULL, @s)", Check);

        // 作成の版への確かめ終わり
        var ack = await AdminExecAsync(
            "INSERT INTO patients.insurance_review_acknowledgement (id, tenant_id, patient_id, insurance_version_id, change_kind, acknowledged_by) VALUES (gen_random_uuid(), @t, @p, @v, 'updated', @s)",
            ("t", t), ("p", p), ("v", Guid.Parse(ins.VersionId)), ("s", staff));
        Assert.Equal(Fk, ack!.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-207-5")]
    public async Task Issue90_REQ207_5_実行用の利用者は保険の4表を書き換えも削除もできない()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await RecordOkAsync(s.Clerk, pid, Medical());
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        foreach (var table in new[] { "insurance", "insurance_version", "insurance_verification", "insurance_review_acknowledgement" })
        {
            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            {
                await using var command = new Npgsql.NpgsqlCommand($"SELECT has_table_privilege('zero_app', 'patients.{table}', '{privilege}')", connection);
                Assert.False((bool)(await command.ExecuteScalarAsync(Ct))!, $"{table} {privilege}");
            }

            await using var column = new Npgsql.NpgsqlCommand($"SELECT has_any_column_privilege('zero_app', 'patients.{table}', 'UPDATE')", connection);
            Assert.False((bool)(await column.ExecuteScalarAsync(Ct))!, $"{table} column UPDATE");
        }
    }
}
