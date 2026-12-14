using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// #612（保険の4表と組合せ番号の対応の3表を書き出し・取り込みの範囲に足す）の実装で足した試験。受入テスト（Issue612InsuranceExportTests、PR #645）が
/// 「拒まれる・何も書かれない」だけを確かめた拒み方の規則の符号と行の番号、組合せ番号の対応の細工（記録者の時点の権限・付け替え・有効な対応の重なり・
/// 組の中身の版の件と種類）、古い版の知らせ、組の中身と外した記録の全列の往復を確かめる（tenant-export.md 19節。受入テストの臨床安全の実装前の確かめの推奨）。
/// 架空のデータだけを使う（保険者番号は都道府県の桁を 00 にした実在しない形。insurance.md 8.4節）。
/// </summary>
[Trait("Issue", "612")]
public sealed class Issue612InsuranceExportImplementationTests : TenantExportTestBase
{
    private const string InsuranceFile = "patients/insurance.ndjson";
    private const string VersionFile = "patients/insurance_version.ndjson";
    private const string VerificationFile = "patients/insurance_verification.ndjson";
    private const string AckFile = "patients/insurance_review_acknowledgement.ndjson";
    private const string ComboLinkFile = "billing_link/insurance_combination_link.ndjson";
    private const string ComboMemberFile = "billing_link/insurance_combination_member.ndjson";
    private const string ComboRemovalFile = "billing_link/insurance_combination_link_removal.ndjson";

    private static readonly string[] Tables =
    [
        "patients.insurance", "patients.insurance_version", "patients.insurance_verification", "patients.insurance_review_acknowledgement",
        "billing_link.insurance_combination_link", "billing_link.insurance_combination_member", "billing_link.insurance_combination_link_removal",
    ];

    private sealed record Ins(string InsuranceId, string VersionId);

    private sealed record Seeded(Scenario S, Guid NurseStaffId, string P1, string P2, string P5, Ins A, string A2, Ins C, Ins D, Ins P5A, Ins P5B, Ins P5C, string L1, string L2, string L3);

    private static JsonObject Medical(string insurer, string number) => new()
    {
        ["kind"] = "medical", ["insurerNumber"] = insurer, ["insuredSymbol"] = "カクウ２", ["insuredNumber"] = number, ["insuredBranch"] = "01",
        ["insuredRelationship"] = "insured", ["validFrom"] = "2026-04-01", ["validTo"] = null,
    };

    private static JsonObject PublicExpense(string payer, string recipient) => new()
    {
        ["kind"] = "public_expense", ["payerNumber"] = payer, ["recipientNumber"] = recipient, ["validFrom"] = null, ["validTo"] = null,
    };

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

    private static async Task<string> LinkAsync(Browser b, string pid, string number, params (int Position, Ins Member)[] members)
    {
        var body = new JsonObject
        {
            ["patientId"] = pid, ["combinationNumber"] = number,
            ["members"] = new JsonArray(members.Select(m => (JsonNode)new JsonObject { ["position"] = m.Position, ["insuranceId"] = m.Member.InsuranceId, ["insuranceVersionId"] = m.Member.VersionId }).ToArray()),
        };
        return (string)(await BodyAsync(await b.PostAsync($"{Api}/{pid}/insurance-combination-links", body), HttpStatusCode.Created))["linkId"]!;
    }

    private async Task<Seeded> SeedAsync()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var clerk = s.Setup.Clerk;
        var (p1, p2) = (s.PatientIds[0], s.PatientIds[1]);
        var nurse = await CreateStaffAsync(s.Tenant, "test-nrs-71", "架空 看護", Role.Nurse);

        var a = await RecordAsync(clerk, p1, Medical("06000053", "2101"));
        var update = Medical("06000053", "2102");
        update.Remove("kind");
        update["patientId"] = p1;
        update["expectedVersionId"] = a.VersionId;
        update["reason"] = "番号の打ち間違い（試験）";
        var a2 = (string)(await BodyAsync(await clerk.PostAsync($"{Api}/{p1}/insurances/{a.InsuranceId}/versions", update), HttpStatusCode.Created))["version"]!["versionId"]!;
        using (var ack = await clerk.PostAsync($"{Api}/{p1}/insurances/{a.InsuranceId}/versions/{a2}/review-acknowledgement", new JsonObject()))
            Assert.Equal(HttpStatusCode.Created, ack.StatusCode);
        using (var verify = await clerk.PostAsync($"{Api}/{p1}/insurances/{a.InsuranceId}/verifications", new JsonObject
        {
            ["patientId"] = p1, ["requestId"] = Guid.NewGuid().ToString(), ["verifiedOn"] = "2026-04-01", ["method"] = "insurance_card",
        }))
            Assert.Equal(HttpStatusCode.Created, verify.StatusCode);
        var c = await RecordAsync(clerk, p1, PublicExpense("54000020", "0000011"));
        var d = await RecordAsync(clerk, p1, Medical("06000061", "2201"));
        using (var retract = await clerk.PostAsync($"{Api}/{p1}/insurances/{d.InsuranceId}/retraction",
            new JsonObject { ["patientId"] = p1, ["expectedVersionId"] = d.VersionId, ["reason"] = "別の患者に記録した（試験）" }))
            Assert.Equal(HttpStatusCode.Created, retract.StatusCode);
        _ = await RecordAsync(clerk, p2, Medical("06000079", "2301"));

        var body = Person(9);
        body["name"] = "試験　六一二実";
        body["nameKana"] = "シケン　ロクイチニジツ";
        var p5 = await RegisterOkAsync(clerk, body);
        using (var link = await clerk.PostAsync($"{Api}/{p5.Id}/receipt-system-link", new JsonObject { ["externalPatientNumber"] = "ZQ6129X", ["confirmedPatientNumber"] = p5.Number }))
            Assert.True(link.IsSuccessStatusCode, $"患者番号の対応づけ：{(int)link.StatusCode}");
        var p5a = await RecordAsync(clerk, p5.Id, Medical("06000087", "5101"));
        var p5b = await RecordAsync(clerk, p5.Id, Medical("06000095", "5102"));
        var p5c = await RecordAsync(clerk, p5.Id, PublicExpense("54000038", "0000012"));
        var l1 = await LinkAsync(clerk, p5.Id, "8421", (0, p5a));
        var l2 = await LinkAsync(clerk, p5.Id, "8421", (0, p5a), (1, p5c)); // 付け替え（l1 を指す）
        var l3 = await LinkAsync(clerk, p5.Id, "8433", (0, p5b));
        using (var removal = await clerk.PostAsync($"{Api}/{p5.Id}/insurance-combination-links/{l3}/removal", new JsonObject { ["patientId"] = p5.Id, ["reason"] = "付け違い（試験）" }))
            Assert.Equal(HttpStatusCode.Created, removal.StatusCode);

        return new Seeded(s, nurse.StaffId, p1, p2, p5.Id, a, a2, c, d, p5a, p5b, p5c, l1, l2, l3);
    }

    private static int Edit(string folder, string file, Func<JsonObject, bool> when, Action<JsonObject> edit)
    {
        var line = 0;
        Rewrite(folder, file, rows =>
        {
            var hits = rows.Select((r, i) => (r, i)).Where(p => when(p.r)).ToList();
            Assert.True(hits.Count == 1, $"{file} に細工の対象の行が1つでない（{hits.Count}）");
            edit(hits[0].r);
            line = hits[0].i + 1;
            return rows;
        });
        return line;
    }

    private static int LineOf(string folder, string file, Func<JsonObject, bool> when) => RowsOf(folder, file).FindIndex(r => when(r)) + 1;

    // ======================= 拒む規則の符号と行（tenant-export.md 19.3） =======================

    [Theory]
    [Trait("Req", "#612-3")]
    [Trait("Hazard", "HZ-301")]
    [InlineData("version_points_to_another_patients_insurance", VersionFile, "reference.patient_mismatch")]
    [InlineData("verification_points_to_another_patients_insurance", VerificationFile, "reference.patient_mismatch")]
    [InlineData("review_ack_for_another_patients_version", AckFile, "reference.patient_mismatch")]
    [InlineData("insurance_without_versions", InsuranceFile, "patients.insurance_without_versions")]
    [InlineData("version_kind_differs_from_insurance", VersionFile, "patients.insurance_kind_mismatch")]
    [InlineData("version_after_retraction", VersionFile, "patients.insurance_version_transition_invalid")]
    [InlineData("prev_status_differs_from_previous_version", VersionFile, "patients.insurance_version_sequence_broken")]
    [InlineData("review_ack_on_a_created_version", AckFile, "patients.insurance_acknowledgement_kind_mismatch")]
    [InlineData("verification_with_unknown_method", VerificationFile, "value.invalid")]
    [InlineData("insured_symbol_with_surrounding_space", VersionFile, "value.invalid")]
    [InlineData("combination_member_points_to_another_patients_version", ComboMemberFile, "reference.patient_mismatch")]
    [InlineData("combination_member_version_of_another_insurance", ComboMemberFile, "billing_link.insurance_combination_member_mismatch")]
    [InlineData("combination_member_public_expense_at_position_0", ComboMemberFile, "billing_link.insurance_combination_member_mismatch")]
    [InlineData("combination_member_version_not_in_export", ComboMemberFile, "reference.missing")]
    [InlineData("combination_link_without_members", ComboLinkFile, "billing_link.insurance_combination_members_invalid")]
    [InlineData("combination_two_active_links_with_the_same_number", ComboLinkFile, "billing_link.insurance_combination_active_duplicate")]
    [InlineData("combination_removal_of_a_replaced_link", ComboRemovalFile, "billing_link.insurance_combination_replaces_mismatch")]
    [InlineData("combination_replaces_a_link_with_another_number", ComboLinkFile, "billing_link.insurance_combination_replaces_mismatch")]
    [InlineData("combination_link_recorded_by_a_nurse", ComboLinkFile, "role.not_held_at_time")]
    [InlineData("combination_removal_by_an_unknown_staff", ComboRemovalFile, "reference.missing")]
    public async Task Insurance_Import_RejectsEachTamperWithTheIntendedRuleAndLine(string tamper, string file, string rule)
    {
        var x = await SeedAsync();
        var f = Clone(await ExportOkAsync(x.S.Tenant));
        int line;
        switch (tamper)
        {
            case "version_points_to_another_patients_insurance":
                line = Edit(f, file, r => (string?)r["id"] == x.C.VersionId, r => r["patientId"] = x.P2);
                break;
            case "verification_points_to_another_patients_insurance":
                line = Edit(f, file, r => (string?)r["insuranceId"] == x.A.InsuranceId, r => r["patientId"] = x.P2);
                break;
            case "review_ack_for_another_patients_version":
                line = Edit(f, file, r => (string?)r["insuranceVersionId"] == x.A2, r => r["patientId"] = x.P2);
                break;
            case "insurance_without_versions":
                Rewrite(f, VersionFile, rows => rows.Where(r => (string?)r["insuranceId"] != x.C.InsuranceId).ToList());
                line = LineOf(f, file, r => (string?)r["id"] == x.C.InsuranceId);
                break;
            case "version_kind_differs_from_insurance":
                line = Edit(f, file, r => (string?)r["id"] == x.A2, r => r["kind"] = "public_expense");
                break;
            case "version_after_retraction":
                // 取り消した D の後に「直した」版3を足した（取り消した件の後に版はない）
                Rewrite(f, file, rows =>
                {
                    var retracted = rows.Single(r => (string?)r["insuranceId"] == x.D.InsuranceId && (int)r["version"]! == 2);
                    var next = (JsonObject)retracted.DeepClone();
                    next["id"] = Guid.NewGuid().ToString();
                    next["version"] = 3;
                    next["prevVersion"] = 2;
                    next["prevStatus"] = "retracted";
                    next["changeKind"] = "updated";
                    next["status"] = "active";
                    rows.Insert(rows.IndexOf(retracted) + 1, next);
                    return rows;
                });
                line = LineOf(f, file, r => (string?)r["insuranceId"] == x.D.InsuranceId && (int)r["version"]! == 3);
                break;
            case "prev_status_differs_from_previous_version":
                line = Edit(f, file, r => (string?)r["id"] == x.A2, r => r["prevStatus"] = "retracted");
                break;
            case "review_ack_on_a_created_version":
                line = Edit(f, file, r => (string?)r["insuranceVersionId"] == x.A2, r => r["insuranceVersionId"] = x.A.VersionId);
                break;
            case "verification_with_unknown_method":
                line = Edit(f, file, r => (string?)r["insuranceId"] == x.A.InsuranceId, r => r["method"] = "telephone");
                break;
            case "insured_symbol_with_surrounding_space":
                line = Edit(f, file, r => (string?)r["id"] == x.A2, r => r["insuredSymbol"] = " カクウ２");
                break;
            case "combination_member_points_to_another_patients_version":
                line = Edit(f, file, r => (string?)r["linkId"] == x.L3, r =>
                {
                    r["insuranceId"] = x.A.InsuranceId;
                    r["insuranceVersionId"] = x.A2;
                });
                break;
            case "combination_member_version_of_another_insurance":
                line = Edit(f, file, r => (string?)r["linkId"] == x.L3, r => r["insuranceVersionId"] = x.P5A.VersionId); // 件は P5B のまま、版は P5A の版
                break;
            case "combination_member_public_expense_at_position_0":
                line = Edit(f, file, r => (string?)r["linkId"] == x.L3, r =>
                {
                    r["insuranceId"] = x.P5C.InsuranceId;
                    r["insuranceVersionId"] = x.P5C.VersionId;
                });
                break;
            case "combination_member_version_not_in_export":
                line = Edit(f, file, r => (string?)r["linkId"] == x.L3, r => r["insuranceVersionId"] = Guid.NewGuid().ToString());
                break;
            case "combination_link_without_members":
                Rewrite(f, ComboMemberFile, rows => rows.Where(r => (string?)r["linkId"] != x.L3).ToList());
                line = LineOf(f, file, r => (string?)r["id"] == x.L3);
                break;
            case "combination_two_active_links_with_the_same_number":
                // 外した L3 の記録を除き、番号を L2 と同じにした（同じ患者・同じ番号の有効な対応が2つ）。後に読む行で拒む
                Rewrite(f, ComboRemovalFile, rows => rows.Where(r => (string?)r["linkId"] != x.L3).ToList());
                Edit(f, file, r => (string?)r["id"] == x.L3, r => r["combinationNumber"] = "8421");
                line = Math.Max(LineOf(f, file, r => (string?)r["id"] == x.L2), LineOf(f, file, r => (string?)r["id"] == x.L3));
                break;
            case "combination_removal_of_a_replaced_link":
                line = Edit(f, file, r => (string?)r["linkId"] == x.L3, r => r["linkId"] = x.L1);
                break;
            case "combination_replaces_a_link_with_another_number":
                line = Edit(f, file, r => (string?)r["id"] == x.L2, r => r["replacesLinkId"] = x.L3);
                break;
            case "combination_link_recorded_by_a_nurse":
                line = Edit(f, file, r => (string?)r["id"] == x.L2, r => r["recordedBy"] = x.NurseStaffId.ToString());
                break;
            case "combination_removal_by_an_unknown_staff":
                line = Edit(f, file, r => (string?)r["linkId"] == x.L3, r => r["removedBy"] = Guid.NewGuid().ToString());
                break;
            default:
                throw new InvalidOperationException(tamper);
        }

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, f);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイル {file} の行の番号 {line} が出ない（出力：{output}）");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        foreach (var table in Tables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        foreach (var fragment in new[] { "06000053", "06000087", "54000038", "カクウ" })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal);
    }

    // ======================= 古い版の知らせ（19.4） =======================

    [Fact]
    [Trait("Req", "#612-2")]
    [Trait("Hazard", "HZ-314")]
    public async Task Insurance_Import_AVersion12ExportReportsInsuranceNotInExportAndTheCurrentVersionDoesNot()
    {
        var x = await SeedAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var old = Clone(folder);
        Issue345FormatVersionTests.MakeVersion13(old); // 版14で足した受付の保険の選択・資格確認（#530）と、版15で足した記録の追記の3列（#548）を先に除く
        string[] files = [InsuranceFile, VersionFile, VerificationFile, AckFile, ComboLinkFile, ComboMemberFile, ComboRemovalFile];
        foreach (var file in files)
            File.Delete(Path.Combine(old, file));
        RewriteManifest(old, m =>
        {
            m["formatVersion"] = 12;
            var entries = m["files"]!.AsArray();
            foreach (var entry in entries.Where(e => files.Contains((string?)e!["path"])).ToList())
                entries.Remove(entry);
        });

        var (exit, output) = await ImportAsync(await NewTargetAsync(), old);
        Assert.True(exit == 0, output);
        Assert.Contains("patients.insurance_not_in_export", output, StringComparison.Ordinal);

        var (exitNow, outputNow) = await ImportAsync(await NewTargetAsync(), folder);
        Assert.True(exitNow == 0, outputNow);
        Assert.DoesNotContain("insurance_not_in_export", outputNow, StringComparison.Ordinal);
    }

    // ======================= 組の中身と外した記録の全列（臨床安全の実装前の確かめの推奨1） =======================

    [Fact]
    [Trait("Req", "#612-1")]
    [Trait("Hazard", "HZ-301")]
    public async Task Insurance_RoundTrip_CombinationMembersAndRemovalsKeepEveryColumnAndStayBoundToTheSameVersions()
    {
        var x = await SeedAsync();
        var (target, _) = await RoundTripAsync(x.S.Tenant);
        foreach (var table in new[] { "billing_link.insurance_combination_link", "billing_link.insurance_combination_member", "billing_link.insurance_combination_link_removal" })
        {
            var sql = $"SELECT (to_jsonb(r) - 'tenant_id')::text FROM {table} r WHERE tenant_id = @t ORDER BY 1";
            var original = await TextsAsync(Root.Database, sql, ("t", x.S.Tenant.Id));
            Assert.NotEmpty(original);
            Assert.Equal(original, await TextsAsync(target.Database, sql, ("t", x.S.Tenant.Id)));
        }

        // 組の中身の版は、取り込み先でも同じ患者の同じ件の版（スキーマをまたぐので外部キーがない。HZ-301）
        Assert.Equal(0, await CountAsync(target.Database, """
            SELECT count(*) FROM billing_link.insurance_combination_member m
            LEFT JOIN patients.insurance_version v ON v.tenant_id = m.tenant_id AND v.id = m.insurance_version_id
            WHERE m.tenant_id = @t AND (v.id IS NULL OR v.patient_id <> m.patient_id OR v.insurance_id <> m.insurance_id)
            """, ("t", x.S.Tenant.Id)));
    }
}
