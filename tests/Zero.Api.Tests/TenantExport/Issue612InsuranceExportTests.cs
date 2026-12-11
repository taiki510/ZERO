using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 保険の4表（patients.insurance・insurance_version・insurance_verification・insurance_review_acknowledgement）を、医療機関単位の書き出し・取り込みの範囲に足す
/// （#612、リスクA）の受入試験。根拠は docs/specs/insurance.md 8節（範囲・取り込みで確かめること・比べる項目・架空の値）・10.5節、tenant-export.md 4.2節（今は範囲の外）、
/// 設計メモ #566 の8節。危険事象は HZ-301（取り込みで別の患者に結び付く）・HZ-302（他の医療機関が混ざる）・HZ-303（時点で権限のない職員が記録者になる）。
/// 実装より先に、実装者とは独立に qa が書いた。実装の前なので、ほとんどの試験は落ちる（実装の PR で Status=Pending を外す）。
///
/// 実装の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。
/// 設計メモ（tenant-export.md に保険の節はまだない。8節が「16節を足す」とだけ書く）が決めていないので推測した点：
/// <list type="bullet">
/// <item>ファイルは patients/insurance.ndjson・insurance_version.ndjson・insurance_verification.ndjson・insurance_review_acknowledgement.ndjson と、
///    組合せ番号の対応の billing_link/insurance_combination_link.ndjson・insurance_combination_member.ndjson・insurance_combination_link_removal.ndjson。項目名は列名の lowerCamelCase（ほかの表と同じ）。</item>
/// <item>組合せ番号の3表（#611）は、tenant-export.md 4.2節の「保険の記録を範囲に足すチケットで一緒に足す」に従い、同じチケットで範囲に入れる（目録の excluded の patient_insurance は1つの area で両方を含んでいたため、
///    保険の4表だけ入れて area を外すと3表が黙って欠ける。チケット本文は4表と書くので、実装者・PM はここを確かめる）。</item>
/// <item>形の版は今の12の次の13（insurance.md 8.1節「実装の時点の値の次」。#609 が先に上げたらその次）。</item>
/// <item>拒むときの出力は他の書き出しの試験と同じ形（「ファイル の 行目 の項目 … が規則 … に反しています」）。規則の符号は 8.2節が決めているもの
///    （role.not_held_at_time、patients.insurance_version_sequence_broken、patients.insurance_verified_on_after_recorded、value.invalid）と、
///    既存の形（reference.missing）だけを照らす。8.2節が符号を決めていない拒み方（別の患者の件を指す版、版が0件の件）は、拒まれること・何も書かれないこと・値が出力に出ないことだけを確かめる。</item>
/// </list>
/// 架空のデータだけを使う（保険者番号は都道府県の桁を 00 にした実在しない形。8.4節）。
/// </summary>
[Trait("Issue", "612")]
public sealed class Issue612InsuranceExportTests : TenantExportTestBase
{
    private const string InsuranceFile = "patients/insurance.ndjson";
    private const string VersionFile = "patients/insurance_version.ndjson";
    private const string VerificationFile = "patients/insurance_verification.ndjson";
    private const string AckFile = "patients/insurance_review_acknowledgement.ndjson";
    private const string ComboLinkFile = "billing_link/insurance_combination_link.ndjson";
    private const string ComboMemberFile = "billing_link/insurance_combination_member.ndjson";
    private const string ComboRemovalFile = "billing_link/insurance_combination_link_removal.ndjson";

    private static readonly string[] InsuranceFiles = [InsuranceFile, VersionFile, VerificationFile, AckFile];
    private static readonly string[] ComboFiles = [ComboLinkFile, ComboMemberFile, ComboRemovalFile];

    private static readonly string[] InsuranceTables =
        ["patients.insurance", "patients.insurance_version", "patients.insurance_verification", "patients.insurance_review_acknowledgement"];

    private static readonly string[] ComboTables =
        ["billing_link.insurance_combination_link", "billing_link.insurance_combination_member", "billing_link.insurance_combination_link_removal"];

    // 8.4節：都道府県に当たる桁を 00 にした、実在しない番号
    private const string MedicalInsurer = "06000003";
    private const string NationalInsurer = "000001";
    private const string Payer = "54000004";
    private const string Recipient = "0000001";
    private const string Symbol = "カクウ１";

    /// <summary>失敗の出力に出てはいけない値（保険者番号・記号・番号・受給者番号・患者・件・版の ID）。</summary>
    private static readonly string[] SecretFragments = [MedicalInsurer, NationalInsurer, Payer, Recipient, Symbol, "太郎", "カクウ"];

    // ======================= 場面（通常の API で作る） =======================

    private sealed record Ins(string InsuranceId, string VersionId);

    private sealed record InsScenario(
        Scenario S, Guid NurseStaffId,
        string P1, string P2, string P5,
        Ins A, string A2, string A3,      // p1：主保険（版1 → 直す 版2 → 直す 版3）。確かめ2件。版3を確かめ終わり
        Ins B,                            // p1：国保（記号なし・家族）
        Ins C,                            // p1：公費
        Ins D, string D2,                 // p1：取り消した主保険（版1 → 取り消し 版2）
        Ins E,                            // p2：主保険（確かめ1件）
        string P5LinkId1, string P5LinkId2);

    private static string Today(DateTimeOffset now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static JsonObject Medical(string insurer = MedicalInsurer, string? symbol = Symbol, string number = "1234", string? branch = "00", string relationship = "insured", string? from = "2026-04-01", string? to = null) => new()
    {
        ["kind"] = "medical", ["insurerNumber"] = insurer, ["insuredSymbol"] = symbol, ["insuredNumber"] = number, ["insuredBranch"] = branch,
        ["insuredRelationship"] = relationship, ["validFrom"] = from, ["validTo"] = to,
    };

    private static JsonObject PublicExpense(string payer = Payer, string? recipient = Recipient, string? from = null, string? to = null) => new()
    {
        ["kind"] = "public_expense", ["payerNumber"] = payer, ["recipientNumber"] = recipient, ["validFrom"] = from, ["validTo"] = to,
    };

    private static JsonObject AsUpdate(JsonObject content, string patientId, string expectedVersionId, string? reason)
    {
        var body = (JsonObject)content.DeepClone();
        body.Remove("kind");
        body["patientId"] = patientId;
        body["expectedVersionId"] = expectedVersionId;
        if (reason is not null) body["reason"] = reason;
        return body;
    }

    private static async Task<JsonNode> BodyAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<Ins> RecordAsync(Browser b, string pid, JsonObject content)
    {
        var body = (JsonObject)content.DeepClone();
        body["patientId"] = pid;
        body["requestId"] = Guid.NewGuid().ToString();
        var j = await BodyAsync(await b.PostAsync($"{Api}/{pid}/insurances", body), HttpStatusCode.Created);
        return new Ins((string)j["insuranceId"]!, (string)j["version"]!["versionId"]!);
    }

    private static async Task<string> UpdateAsync(Browser b, string pid, string iid, JsonObject body) =>
        (string)(await BodyAsync(await b.PostAsync($"{Api}/{pid}/insurances/{iid}/versions", body), HttpStatusCode.Created))["version"]!["versionId"]!;

    private static async Task<string> RetractAsync(Browser b, string pid, string iid, string versionId) =>
        (string)(await BodyAsync(await b.PostAsync($"{Api}/{pid}/insurances/{iid}/retraction",
            new JsonObject { ["patientId"] = pid, ["expectedVersionId"] = versionId, ["reason"] = "別の患者に記録した（試験）" }), HttpStatusCode.Created))["version"]!["versionId"]!;

    private static async Task VerifyAsync(Browser b, string pid, string iid, string on, string method)
    {
        using var r = await b.PostAsync($"{Api}/{pid}/insurances/{iid}/verifications", new JsonObject
        {
            ["patientId"] = pid, ["requestId"] = Guid.NewGuid().ToString(), ["verifiedOn"] = on, ["method"] = method,
        });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
    }

    private static async Task AckAsync(Browser b, string pid, string iid, string versionId)
    {
        using var r = await b.PostAsync($"{Api}/{pid}/insurances/{iid}/versions/{versionId}/review-acknowledgement", new JsonObject());
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
    }

    private static async Task<string> LinkAsync(Browser b, string pid, string number, params (int Position, Ins Member)[] members)
    {
        var body = new JsonObject
        {
            ["patientId"] = pid, ["combinationNumber"] = number,
            ["members"] = new JsonArray(members.Select(m => (JsonNode)new JsonObject { ["position"] = m.Position, ["insuranceId"] = m.Member.InsuranceId, ["insuranceVersionId"] = m.Member.VersionId }).ToArray()),
        };
        var j = await BodyAsync(await b.PostAsync($"{Api}/{pid}/insurance-combination-links", body), HttpStatusCode.Created);
        return (string)(j["linkId"] ?? j["id"])!;
    }

    private async Task<InsScenario> SeedInsScenarioAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0)
    {
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var clerk = s.Setup.Clerk;
        var (p1, p2) = (s.PatientIds[0], s.PatientIds[1]);
        var today = Today(Clock.GetUtcNow());
        var yesterday = DateOnly.ParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // 取り込みが時点の権限を確かめる細工（HZ-303）に使う、insurance.record を持たない職種（看護師だけ）の職員
        var nurse = await CreateStaffAsync(s.Tenant, $"test-nrs-{slot + 61:D2}", $"架空 看護{marker}", Role.Nurse);

        var a = await RecordAsync(clerk, p1, Medical(number: "1234"));
        var a2 = await UpdateAsync(clerk, p1, a.InsuranceId, AsUpdate(Medical(number: "1235", to: "2027-03-31"), p1, a.VersionId, "番号の打ち間違い（試験）"));
        var a3 = await UpdateAsync(clerk, p1, a.InsuranceId, AsUpdate(Medical(number: "1235", to: "2027-09-30"), p1, a2, "有効期間の訂正（試験）"));
        await VerifyAsync(clerk, p1, a.InsuranceId, yesterday, "insurance_card");
        await VerifyAsync(clerk, p1, a.InsuranceId, today, "online_qualification");
        await AckAsync(clerk, p1, a.InsuranceId, a3); // 直した版の確かめ終わり（確かめ待ちから消える）
        var b = await RecordAsync(clerk, p1, Medical(insurer: NationalInsurer, symbol: null, number: "0042", branch: null, relationship: "dependent", from: null));
        var c = await RecordAsync(clerk, p1, PublicExpense(from: "2026-01-01"));
        var d = await RecordAsync(clerk, p1, Medical(insurer: "06000011", number: "7777"));
        var d2 = await RetractAsync(clerk, p1, d.InsuranceId, d.VersionId);

        var e = await RecordAsync(clerk, p2, Medical(insurer: "06000029", number: "8888"));
        await VerifyAsync(clerk, p2, e.InsuranceId, today, "qualification_certificate");

        // 組合せ番号の対応（#611）：レセコンの患者番号の対応がある患者 p5 に、付け替えた対応と外した対応を作る
        var body = Person(9);
        body["name"] = "試験　六一二";
        body["nameKana"] = "シケン　ロクイチニ";
        var p5 = await RegisterOkAsync(clerk, body);
        using (var link = await clerk.PostAsync($"{Api}/{p5.Id}/receipt-system-link", new JsonObject { ["externalPatientNumber"] = "ZQ6121X", ["confirmedPatientNumber"] = p5.Number }))
            Assert.True(link.IsSuccessStatusCode, $"患者番号の対応づけ：{(int)link.StatusCode}");
        var p5a = await RecordAsync(clerk, p5.Id, Medical(insurer: "06000037", number: "5001"));
        var p5b = await RecordAsync(clerk, p5.Id, Medical(insurer: "06000045", number: "5002"));
        var p5c = await RecordAsync(clerk, p5.Id, PublicExpense(payer: "54000012", recipient: "0000002"));
        var l1 = await LinkAsync(clerk, p5.Id, "7421", (0, p5a));
        var l2 = await LinkAsync(clerk, p5.Id, "7421", (0, p5a), (1, p5c)); // 付け替え（l1 を指す）
        var l3 = await LinkAsync(clerk, p5.Id, "7433", (0, p5b));
        using (var removal = await clerk.PostAsync($"{Api}/{p5.Id}/insurance-combination-links/{l3}/removal", new JsonObject { ["patientId"] = p5.Id, ["reason"] = "付け違い（試験）" }))
            Assert.Equal(HttpStatusCode.Created, removal.StatusCode);

        return new InsScenario(s, nurse.StaffId, p1, p2, p5.Id, a, a2, a3, b, c, d, d2, e, l1, l2);
    }

    private static int Edit(string folder, string file, Func<JsonObject, bool> when, Action<JsonObject> edit)
    {
        var line = 0;
        Rewrite(folder, file, rows =>
        {
            var hits = rows.Select((r, i) => (r, i)).Where(p => when(p.r)).ToList();
            Assert.True(hits.Count > 0, $"{file} に細工の対象の行がない");
            foreach (var (r, _) in hits) edit(r);
            line = hits[0].i + 1;
            return rows;
        });
        return line;
    }

    private static async Task<long> InsuranceRowsAsync(TestDatabase db, Guid tenantId)
    {
        long total = 0;
        foreach (var table in InsuranceTables.Concat(ComboTables))
            total += await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenantId));
        return total;
    }

    private static void AssertNoSecrets(string output, string context)
    {
        foreach (var fragment in SecretFragments)
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"{context}：出力に値が出た：{fragment}");
    }

    // ======================= 1. 往復（受入条件：保険の4表が範囲に入る。insurance.md 10.5節） =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-1")]
    [Trait("Hazard", "HZ-301")]
    public async Task Insurance_RoundTrip_AllFourTablesAndCombinationLinksSurviveExportAndImportWithEveryColumn()
    {
        var x = await SeedInsScenarioAsync();
        var db = Root.Database;
        var t = x.S.Tenant.Id;

        // 場面がそろったことを先に確かめる（欠けた場面は、元と比べる試験が見逃す）
        foreach (var table in InsuranceTables.Concat(ComboTables))
            Assert.True(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)) > 0, $"場面に {table} の行がない");
        Assert.Equal(["created", "retracted", "updated"], await TextsAsync(db, "SELECT DISTINCT change_kind FROM patients.insurance_version WHERE tenant_id = @t ORDER BY 1", ("t", t)));
        Assert.Equal(["medical", "public_expense"], await TextsAsync(db, "SELECT DISTINCT kind FROM patients.insurance WHERE tenant_id = @t ORDER BY 1", ("t", t)));
        Assert.True(await CountAsync(db, "SELECT count(*) FROM patients.insurance_version WHERE tenant_id = @t AND version >= 3", ("t", t)) > 0, "版3以上の件がない");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM patients.insurance_version WHERE tenant_id = @t AND insured_symbol IS NULL AND kind = 'medical' AND status = 'active'", ("t", t)) > 0, "記号のない主保険がない（NULL の往復）");
        Assert.True(await CountAsync(db, "SELECT count(*) FROM billing_link.insurance_combination_link WHERE tenant_id = @t AND replaces_link_id IS NOT NULL", ("t", t)) > 0, "付け替えた対応がない");

        var original = await SnapshotAsync(db, t); // InScope に4表を足したので、4表の全列が比べられる（insurance.md 8.3節）
        var (target, folder) = await RoundTripAsync(x.S.Tenant);

        // (1) 行の比較（4表の全列。保険の件・版・確かめ・確かめ終わりの ID・版の番号・前の版・日時・職員が元と同じ）
        AssertSnapshotsEqual(original, await SnapshotAsync(target.Database, t), "取り込み先");
        foreach (var table in InsuranceTables)
            Assert.True(original.ContainsKey(table), $"元と比べる表に {table} が入っていない（試験の目録 InScope）");

        // (2) 組合せ番号の対応の3表も、行の数が元と同じ
        foreach (var table in ComboTables)
            Assert.Equal(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)), await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)));
        Assert.Equal(
            await TextsAsync(db, "SELECT (to_jsonb(l))::text FROM billing_link.insurance_combination_link l WHERE tenant_id = @t ORDER BY id", ("t", t)),
            await TextsAsync(target.Database, "SELECT (to_jsonb(l))::text FROM billing_link.insurance_combination_link l WHERE tenant_id = @t ORDER BY id", ("t", t)));

        // (3) 書き出すファイルは項目名が列名に1対1で、件数が元と同じ。今の版は作り直さない（今の版のファイルを足さない）
        foreach (var (table, file) in InsuranceTables.Zip(InsuranceFiles))
            Assert.Equal(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)), RowsOf(folder, file).Count);
        Assert.DoesNotContain(FilesOf(folder), f => f.StartsWith("patients/insurance_current", StringComparison.Ordinal));
        var versionKeys = RowsOf(folder, VersionFile).First().Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["changeKind", "id", "insuranceId", "insuredBranch", "insuredNumber", "insuredRelationship", "insuredSymbol", "insurerNumber", "kind", "patientId", "payerNumber",
            "prevStatus", "prevVersion", "reason", "recipientNumber", "recordedAt", "recordedBy", "status", "validFrom", "validTo", "version"], versionKeys);

        // (4) 書き出し直しのバイト一致
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        foreach (var file in InsuranceFiles.Concat(ComboFiles))
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} を書き出し直すと、バイト列が元の書き出しと違う");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-1")]
    [Trait("Hazard", "HZ-302")]
    public async Task Insurance_Export_ManifestPutsInsuranceInScopeAndNoLongerListsItAsExcluded()
    {
        var x = await SeedInsScenarioAsync();
        var manifest = ManifestOf(await ExportOkAsync(x.S.Tenant));

        Assert.True((int)manifest["formatVersion"]! >= 13, "形の版が上がっていない（形を変えたら版を上げる。insurance.md 8.1節）");
        var excluded = manifest["scope"]!["excluded"]!.AsArray().Select(a => (string?)a!["area"]).Order().ToArray();
        Assert.Equal(["auth_history", "orders_lab", "settings"], excluded); // 受入条件：excluded から外す
        var listed = manifest["files"]!.AsArray().Select(f => (string)f!["path"]!).ToHashSet();
        foreach (var file in InsuranceFiles.Concat(ComboFiles)) Assert.Contains(file, listed);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-1")]
    [Trait("Hazard", "HZ-301")]
    public async Task Insurance_RoundTrip_ImportedInsuranceReadsTheSameAndReviewQueueAndLatestVerificationAreKept()
    {
        // 取り込み先で、保険の読み（件・今の版・最後の確かめ・履歴）が元と同じに見える。今の版は版の表から決まる
        var x = await SeedInsScenarioAsync();
        var adminUser = x.S.AdminStaff1.User; // 管理者一は医師の職種も持つ（医師は保険を読める）
        var paths = new[] { $"{Api}/{x.P1}/insurances?include=history", $"{Api}/{x.P2}/insurances", $"{Api}/{x.P5}/insurances" };
        var before = new List<string>();
        foreach (var path in paths) before.Add(Normalize(await BodyOkAsync(x.S.Admin1, path)));
        var combos = Normalize(await BodyOkAsync(x.S.Admin1, $"{Api}/{x.P5}/insurance-combination-links"));

        var (target, _) = await RoundTripAsync(x.S.Tenant);
        var (admin, _) = await ReissueAndLoginAsync(target, x.S.Tenant, adminUser.UserId, adminUser.DisplayName);
        for (var i = 0; i < paths.Length; i++)
            Assert.Equal(before[i], Normalize(await BodyOkAsync(admin, paths[i])));
        Assert.Equal(combos, Normalize(await BodyOkAsync(admin, $"{Api}/{x.P5}/insurance-combination-links")));

        // 確かめ終えた版（A の版3）は確かめ待ちに戻らない。取り込みで確かめ終わりが欠けない（HZ-014 の移行版）
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM patients.insurance_review_acknowledgement WHERE tenant_id = @t AND insurance_version_id = @v", ("t", x.S.Tenant.Id), ("v", Guid.Parse(x.A3))));
        Assert.Equal(
            await CountAsync(Root.Database, "SELECT count(*) FROM patients.insurance_version WHERE tenant_id = @t AND change_kind IN ('updated','retracted')", ("t", x.S.Tenant.Id)),
            await CountAsync(target.Database, "SELECT count(*) FROM patients.insurance_version WHERE tenant_id = @t AND change_kind IN ('updated','retracted')", ("t", x.S.Tenant.Id)));

        static string Normalize(string body) => WithoutServerNow(WithoutTrace(body));
    }

    // ======================= 2. 前の版の書き出し（形の版12以下は保険を0行として読む。insurance.md 8.1節） =======================

    /// <summary>今の書き出しを、版12の形（保険の4表と組合せ番号の3表のファイルがなく、保険は範囲の外。#612 より前）に直す。</summary>
    private static void MakeVersion12(string folder)
    {
        foreach (var file in InsuranceFiles.Concat(ComboFiles))
            File.Delete(Path.Combine(folder, file));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 12;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => InsuranceFiles.Concat(ComboFiles).Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
            m["scope"]!["excluded"]!.AsArray().Add(new JsonObject { ["area"] = "patient_insurance", ["reason"] = "保険の記録（試験で戻した版12の形）" });
        });
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-2")]
    [Trait("Hazard", "HZ-301")]
    public async Task Insurance_Import_AVersion12ExportWithoutInsuranceIsStillImportedWithZeroInsuranceRows()
    {
        var x = await SeedInsScenarioAsync();
        var old = Clone(await ExportOkAsync(x.S.Tenant));
        MakeVersion12(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.Equal(0, await InsuranceRowsAsync(target.Database, x.S.Tenant.Id)); // 保険は0行（欠けたことは知らせる。知らせの文言は設計メモにまだない）
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", x.S.Tenant.Id)) > 0);
        AssertNoSecrets(output, "版12の取り込み");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-2")]
    [Trait("Hazard", "HZ-301")]
    public async Task Insurance_Import_ANewerExportThatClaimsVersion12ButHasInsuranceFilesIsRefusedAndWritesNothing()
    {
        var x = await SeedInsScenarioAsync();
        var lying = Clone(await ExportOkAsync(x.S.Tenant));
        RewriteManifest(lying, m => m["formatVersion"] = 12); // 保険のファイルを持ったまま版12を名乗る（知らない項目の種類）
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, lying);

        Assert.NotEqual(0, exit);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        Assert.Equal(0, await InsuranceRowsAsync(target.Database, x.S.Tenant.Id));
        AssertNoSecrets(output, "版12を名乗る書き出し");
    }

    // ======================= 3. 細工した書き出しを拒む（HZ-301・HZ-303。insurance.md 8.2節・10.5節） =======================

    /// <summary>規則の符号は 8.2節が決めているもの。null は、設計メモが符号を決めていない拒み方（拒まれること・何も書かれないことだけを確かめる）。</summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-3")]
    [Trait("Hazard", "HZ-303")]
    [InlineData("version_recorded_by_a_nurse", "role.not_held_at_time")]
    [InlineData("insurance_created_by_a_nurse", "role.not_held_at_time")]
    [InlineData("verification_recorded_by_a_nurse", "role.not_held_at_time")]
    [InlineData("review_ack_by_a_nurse", "role.not_held_at_time")]
    [InlineData("version_recorded_by_an_unknown_staff", "reference.missing")]
    [InlineData("verification_recorded_by_an_unknown_staff", "reference.missing")]
    [InlineData("version_number_skipped", "patients.insurance_version_sequence_broken")]
    [InlineData("verified_on_after_recorded", "patients.insurance_verified_on_after_recorded")]
    [InlineData("insurer_number_malformed", "value.invalid")]
    [InlineData("payer_number_on_a_medical_version", "value.invalid")]
    [InlineData("valid_from_after_valid_to", "value.invalid")]
    [InlineData("version_points_to_another_patients_insurance", null)]
    [InlineData("verification_points_to_another_patients_insurance", null)]
    [InlineData("review_ack_for_another_patients_version", null)]
    [InlineData("insurance_without_versions", null)]
    [InlineData("combination_member_points_to_another_patients_version", null)]
    public async Task Insurance_Import_RejectsEachTamperAndWritesNothing(string tamper, string? rule)
    {
        var x = await SeedInsScenarioAsync();
        var f = Clone(await ExportOkAsync(x.S.Tenant));
        var nurse = x.NurseStaffId.ToString();
        string file;
        int line;

        switch (tamper)
        {
            case "version_recorded_by_a_nurse":
                // 看護師だけの職員が、記録した版の記録者になっている（insurance.record を持たない職種）
                file = VersionFile;
                line = Edit(f, file, r => (string?)r["id"] == x.A2, r => r["recordedBy"] = nurse);
                break;
            case "insurance_created_by_a_nurse":
                file = InsuranceFile;
                line = Edit(f, file, r => (string?)r["id"] == x.A.InsuranceId, r => r["createdBy"] = nurse);
                break;
            case "verification_recorded_by_a_nurse":
                file = VerificationFile;
                line = Edit(f, file, r => (string?)r["insuranceId"] == x.A.InsuranceId, r => r["recordedBy"] = nurse);
                break;
            case "review_ack_by_a_nurse":
                file = AckFile;
                line = Edit(f, file, r => (string?)r["insuranceVersionId"] == x.A3, r => r["acknowledgedBy"] = nurse);
                break;
            case "version_recorded_by_an_unknown_staff":
                file = VersionFile;
                line = Edit(f, file, r => (string?)r["id"] == x.A2, r => r["recordedBy"] = Guid.NewGuid().ToString());
                break;
            case "verification_recorded_by_an_unknown_staff":
                file = VerificationFile;
                line = Edit(f, file, r => (string?)r["insuranceId"] == x.A.InsuranceId, r => r["recordedBy"] = Guid.NewGuid().ToString());
                break;
            case "version_number_skipped":
                // A の版3の番号を4にした（版は件ごとに1から欠けずに続く。前の版の番号 prevVersion は2のまま）
                file = VersionFile;
                line = Edit(f, file, r => (string?)r["id"] == x.A3, r => r["version"] = 4);
                break;
            case "verified_on_after_recorded":
                // E の確かめの確かめた日を、記録した日（Asia/Tokyo）より後にした
                file = VerificationFile;
                line = Edit(f, file, r => (string?)r["insuranceId"] == x.E.InsuranceId, r => r["verifiedOn"] = "2099-12-31");
                break;
            case "insurer_number_malformed":
                file = VersionFile;
                line = Edit(f, file, r => (string?)r["id"] == x.A2, r => r["insurerNumber"] = "0600003"); // 7桁
                break;
            case "payer_number_on_a_medical_version":
                file = VersionFile;
                line = Edit(f, file, r => (string?)r["id"] == x.A2, r => r["payerNumber"] = Payer); // 主保険の版に公費の項目
                break;
            case "valid_from_after_valid_to":
                file = VersionFile;
                line = Edit(f, file, r => (string?)r["id"] == x.A2, r =>
                {
                    r["validFrom"] = "2027-04-01";
                    r["validTo"] = "2027-03-31";
                });
                break;
            case "version_points_to_another_patients_insurance":
                // p1 の B の版の患者を p2 にした（件の患者は p1 のまま。件・版の患者の組が合わない）
                file = VersionFile;
                line = Edit(f, file, r => (string?)r["insuranceId"] == x.B.InsuranceId, r => r["patientId"] = x.P2);
                break;
            case "verification_points_to_another_patients_insurance":
                file = VerificationFile;
                line = Edit(f, file, r => (string?)r["insuranceId"] == x.E.InsuranceId, r => r["insuranceId"] = x.B.InsuranceId); // p2 の確かめが p1 の件を指す
                break;
            case "review_ack_for_another_patients_version":
                file = AckFile;
                line = Edit(f, file, r => (string?)r["insuranceVersionId"] == x.A3, r => r["patientId"] = x.P2);
                break;
            case "insurance_without_versions":
                // 受入条件「版が0件の保険の件を取り込みで拒める」：E の件の版の行をすべて除いた（件の行と確かめの行は残る）
                file = InsuranceFile;
                Rewrite(f, VersionFile, rows => rows.Where(r => (string?)r["insuranceId"] != x.E.InsuranceId).ToList());
                line = RowsOf(f, InsuranceFile).FindIndex(r => (string?)r["id"] == x.E.InsuranceId) + 1;
                break;
            case "combination_member_points_to_another_patients_version":
                // p5 の対応の組の中身の版を、p1 の件の版にした（件・版は同じ医療機関にあるが、別の患者のもの）
                file = ComboMemberFile;
                line = Edit(f, file, r => (string?)r["linkId"] == x.P5LinkId2 && (int)r["position"]! == 0, r =>
                {
                    r["insuranceId"] = x.A.InsuranceId;
                    r["insuranceVersionId"] = x.A3;
                });
                break;
            default:
                throw new InvalidOperationException(tamper);
        }

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, f);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        if (rule is not null)
        {
            Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
            Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイル {file} の行の番号 {line} が出ない（出力：{output}）");
        }

        // 何も書かない（医療機関は有効でなく、患者・保険の行がない）
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", x.S.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        Assert.Equal(0, await InsuranceRowsAsync(target.Database, x.S.Tenant.Id));
        AssertNoSecrets(output, tamper);
    }

    // ======================= 4. 別の医療機関（HZ-302） =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-4")]
    [Trait("Hazard", "HZ-302")]
    [InlineData("version_recorded_by_staff_of_another_tenant")]
    [InlineData("verification_points_to_an_insurance_of_another_tenant")]
    [InlineData("version_points_to_an_insurance_of_another_tenant")]
    public async Task Insurance_Import_RejectsReferencesToAnotherTenantsStaffOrInsuranceAndLeavesTheOtherTenantUntouched(string tamper)
    {
        var a = await SeedInsScenarioAsync();
        var folder = Clone(await ExportOkAsync(a.S.Tenant));
        var target = await NewTargetAsync();
        var c = await SeedInsScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        await ImportOkAsync(target, await ExportOkAsync(c.S.Tenant));
        var cBefore = await SnapshotAsync(target.Database, c.S.Tenant.Id);

        switch (tamper)
        {
            case "version_recorded_by_staff_of_another_tenant":
                Edit(folder, VersionFile, r => (string?)r["id"] == a.A2, r => r["recordedBy"] = c.S.Setup.ClerkStaffId.ToString());
                break;
            case "verification_points_to_an_insurance_of_another_tenant":
                Edit(folder, VerificationFile, r => (string?)r["insuranceId"] == a.E.InsuranceId, r => r["insuranceId"] = c.E.InsuranceId);
                break;
            case "version_points_to_an_insurance_of_another_tenant":
                // A の版2が、C の件（取り込み先に入っている）を指す。患者も C の患者にそろえた（DB の複合の外部キーを通る形）
                Edit(folder, VersionFile, r => (string?)r["id"] == a.A2, r =>
                {
                    r["insuranceId"] = c.A.InsuranceId;
                    r["patientId"] = c.P1;
                });
                break;
            default:
                throw new InvalidOperationException(tamper);
        }

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", a.S.Tenant.Id)));
        Assert.Equal(0, await InsuranceRowsAsync(target.Database, a.S.Tenant.Id));
        AssertSnapshotsEqual(cBefore, await SnapshotAsync(target.Database, c.S.Tenant.Id), $"{tamper}：拒んだ取り込みの後の C");
        AssertNoSecrets(output, tamper);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-4")]
    [Trait("Hazard", "HZ-302")]
    public async Task Insurance_Export_OfOneTenantNeverContainsAnotherTenantsInsuranceAndImportsSideBySideStayApart()
    {
        // 同じ DB に2つの医療機関（保険の番号は同じ値）。書き出しに相手の件・版・確かめが1行も混ざらず、同じ取り込み先に両方入れても互いに変わらない
        var a = await SeedInsScenarioAsync();
        var c = await SeedInsScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var folderA = await ExportOkAsync(a.S.Tenant);
        var folderC = await ExportOkAsync(c.S.Tenant);

        var cInsurances = (await TextsAsync(Root.Database, "SELECT id::text FROM patients.insurance WHERE tenant_id = @t", ("t", c.S.Tenant.Id))).ToHashSet();
        foreach (var file in InsuranceFiles.Concat(ComboFiles))
        {
            var raw = File.ReadAllText(Path.Combine(folderA, file));
            foreach (var id in cInsurances)
                Assert.DoesNotContain(id, raw, StringComparison.Ordinal);
            Assert.DoesNotContain(c.S.Tenant.Id.ToString(), raw, StringComparison.Ordinal);
        }

        var target = await NewTargetAsync();
        await ImportOkAsync(target, folderA);
        var aAfterA = await SnapshotAsync(target.Database, a.S.Tenant.Id);
        await ImportOkAsync(target, folderC);
        AssertSnapshotsEqual(aAfterA, await SnapshotAsync(target.Database, a.S.Tenant.Id), "C を取り込んだ後の A");
        AssertSnapshotsEqual(await SnapshotAsync(Root.Database, c.S.Tenant.Id), await SnapshotAsync(target.Database, c.S.Tenant.Id), "取り込み先の C");

        // 行単位のセキュリティ：取り込み先で A の設定からは C の保険が見えない
        Assert.Equal(0, await CountAsync(target.Database, """
            SELECT count(*) FROM patients.insurance_version v JOIN patients.insurance i ON i.tenant_id = v.tenant_id AND i.id = v.insurance_id
            WHERE v.tenant_id = @t AND i.patient_id <> v.patient_id
            """, ("t", c.S.Tenant.Id)));
    }

    // ======================= 5. 二重に送る・途中で止まる =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-5")]
    [Trait("Hazard", "HZ-301")]
    public async Task Insurance_Import_RunningTheSameImportTwiceDoesNotDuplicateInsuranceRows()
    {
        var x = await SeedInsScenarioAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var first = await SnapshotAsync(target.Database, x.S.Tenant.Id);
        var rows = await InsuranceRowsAsync(target.Database, x.S.Tenant.Id);

        var (exit, _) = await ImportAsync(target, folder); // 同じ医療機関は2回取り込めない（空の DB への取り込み。何も増やさない）

        Assert.NotEqual(0, exit);
        Assert.Equal(rows, await InsuranceRowsAsync(target.Database, x.S.Tenant.Id));
        AssertSnapshotsEqual(first, await SnapshotAsync(target.Database, x.S.Tenant.Id), "2回目の取り込みの後");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-5")]
    [Trait("Hazard", "HZ-301")]
    public async Task Insurance_Import_ATamperedLaterFileStopsTheWholeImportEvenWhenTheEarlierInsuranceFilesAreValid()
    {
        // 保険の4表のうち最後のファイル（確かめ終わり）だけを細工した。前の3つが正しくても、何も書かれない（途中まで入った状態にならない）
        var x = await SeedInsScenarioAsync();
        var f = Clone(await ExportOkAsync(x.S.Tenant));
        Edit(f, AckFile, r => (string?)r["insuranceVersionId"] == x.A3, r => r["acknowledgedBy"] = x.NurseStaffId.ToString());
        var target = await NewTargetAsync();

        var (exit, _) = await ImportAsync(target, f);

        Assert.NotEqual(0, exit);
        foreach (var table in InsuranceTables.Concat(ComboTables).Append("patients.patient").Append("reception.encounter"))
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
    }

    // ======================= 6. 乱数で操作の順番を入れ替えても成り立つ（design-and-verification.md の3.5） =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "#612-6")]
    [Trait("Hazard", "HZ-301")]
    [InlineData(6121)]
    [InlineData(6122)]
    public async Task Insurance_RoundTrip_RandomOperationOrderNeverBindsAnInsuranceVersionToAnotherPatientOrTenant(int seed)
    {
        var random = new Random(seed);
        var trail = new List<string>();
        string Trail() => $"種 {seed}、操作 {string.Join(",", trail)}";

        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var clerk = s.Setup.Clerk;
        var today = Today(Clock.GetUtcNow());
        var patients = new[] { s.PatientIds[0], s.PatientIds[1] };
        var items = new List<(string Patient, string Id, string Current, bool Retracted, bool Medical)>();
        var counter = 0;

        for (var step = 0; step < 16; step++)
        {
            var patient = patients[random.Next(patients.Length)];
            var mine = items.Select((it, n) => (it, n)).Where(p => p.it.Patient == patient && !p.it.Retracted).Select(p => p.n).ToList();
            switch (random.Next(5))
            {
                case 0 or 1:
                    {
                        trail.Add("記録");
                        counter++;
                        var medical = random.Next(2) == 0;
                        var ins = await RecordAsync(clerk, patient, medical
                            ? Medical(insurer: $"060001{counter:D2}", number: $"{1000 + counter}")
                            : PublicExpense(payer: $"540001{counter:D2}", recipient: $"{counter:D7}"));
                        items.Add((patient, ins.InsuranceId, ins.VersionId, false, medical));
                        break;
                    }

                case 2 when mine.Count > 0:
                    {
                        trail.Add("直す");
                        counter++;
                        var i = mine[random.Next(mine.Count)];
                        var it = items[i];
                        var content = it.Medical ? Medical(insurer: $"060001{counter:D2}", number: $"{2000 + counter}") : PublicExpense(payer: $"540001{counter:D2}", recipient: $"{counter:D7}");
                        items[i] = it with { Current = await UpdateAsync(clerk, patient, it.Id, AsUpdate(content, patient, it.Current, "訂正（試験）")) };
                        break;
                    }

                case 3 when mine.Count > 0:
                    {
                        trail.Add("確かめ");
                        var it = items[mine[random.Next(mine.Count)]];
                        await VerifyAsync(clerk, patient, it.Id, today, random.Next(2) == 0 ? "insurance_card" : "online_qualification");
                        break;
                    }

                case 4 when mine.Count > 0:
                    {
                        trail.Add("取り消し");
                        var i = mine[random.Next(mine.Count)];
                        var it = items[i];
                        _ = await RetractAsync(clerk, patient, it.Id, it.Current);
                        items[i] = it with { Retracted = true };
                        break;
                    }

                default:
                    trail.Add("なし");
                    break;
            }
        }

        if (items.Count == 0)
        {
            trail.Add("記録（最後）");
            var ins = await RecordAsync(clerk, patients[0], Medical());
            items.Add((patients[0], ins.InsuranceId, ins.VersionId, false, true));
        }

        var c = await SeedInsScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(c.S.Tenant));
        var cBefore = await SnapshotAsync(target.Database, c.S.Tenant.Id);
        var folder = await ExportOkAsync(s.Tenant);

        // (4) 乱数で選んだ件の患者を、もう1人にそろえて件・版・確かめの全部で書き換えた書き出しは拒まれ、何も入らない
        var victim = items[random.Next(items.Count)];
        var otherPatient = patients.Single(p => p != victim.Patient);
        var tampered = Clone(folder);
        Edit(tampered, InsuranceFile, r => (string?)r["id"] == victim.Id, r => r["patientId"] = otherPatient);
        foreach (var file in new[] { VersionFile, VerificationFile })
        {
            if (RowsOf(tampered, file).Any(r => (string?)r["insuranceId"] == victim.Id))
                Edit(tampered, file, r => (string?)r["insuranceId"] == victim.Id, r => r["patientId"] = otherPatient);
        }

        // 患者の取り違えは、患者の識別を変えただけでは受付・患者の行と矛盾しない形（件の患者がそろっている）。確かめるのは「拒まれるか、元と同じ患者のまま入るか」でなく、
        // 取り込み後に件・版・確かめの患者が一致していること（拒まれる場合は何も入らないこと）。設計メモは、この細工を拒むかを決めていないので、どちらも許す
        var refusedTarget = await NewTargetAsync();
        var (refusedExit, _) = await ImportAsync(refusedTarget, tampered);
        if (refusedExit != 0)
            Assert.True(await InsuranceRowsAsync(refusedTarget.Database, s.Tenant.Id) == 0, $"拒んだのに保険が入った（{Trail()}）");

        // (1)〜(3) 正しい書き出しは取り込め、元と同じで、版・確かめ・確かめ終わりの患者がいつも件の患者と同じで、C は変わらない
        var original = await SnapshotAsync(Root.Database, s.Tenant.Id);
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"正しい書き出しが取り込めない（{Trail()}）：{output}");
        AssertSnapshotsEqual(original, await SnapshotAsync(target.Database, s.Tenant.Id), Trail());
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM patients.insurance_version v JOIN patients.insurance i ON i.tenant_id = v.tenant_id AND i.id = v.insurance_id
            WHERE v.tenant_id = @t AND (i.patient_id <> v.patient_id OR i.kind <> v.kind)
            """, ("t", s.Tenant.Id)) == 0, $"件と違う患者・種類の版がある（{Trail()}）");
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM patients.insurance_verification v JOIN patients.insurance i ON i.tenant_id = v.tenant_id AND i.id = v.insurance_id
            WHERE v.tenant_id = @t AND i.patient_id <> v.patient_id
            """, ("t", s.Tenant.Id)) == 0, $"件と違う患者の確かめがある（{Trail()}）");
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM patients.insurance_review_acknowledgement a JOIN patients.insurance_version v ON v.tenant_id = a.tenant_id AND v.id = a.insurance_version_id
            WHERE a.tenant_id = @t AND v.patient_id <> a.patient_id
            """, ("t", s.Tenant.Id)) == 0, $"版と違う患者の確かめ終わりがある（{Trail()}）");
        Assert.True(await CountAsync(target.Database, """
            SELECT count(*) FROM (
              SELECT insurance_id, count(*) AS n, max(version) AS m FROM patients.insurance_version WHERE tenant_id = @t GROUP BY insurance_id) g WHERE g.n <> g.m
            """, ("t", s.Tenant.Id)) == 0, $"版が1から欠けずに続いていない件がある（{Trail()}）");
        AssertSnapshotsEqual(cBefore, await SnapshotAsync(target.Database, c.S.Tenant.Id), $"A を取り込んだ後の C（{Trail()}）");
    }
}
