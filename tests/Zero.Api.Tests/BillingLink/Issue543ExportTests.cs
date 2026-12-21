using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験 LN-12：書き出し・取り込みの往復と細工（billing-medical-data.md 12.12。病名の Issue554BillingLinkDiseaseExportTests と同じ形）。
/// ファイルの名前（billing_link/submission_lab_item.ndjson・submission_nutrition_item.ndjson）と項目の名前（lowerCamelCase。labOrderVersionId・testClaimCode・
/// recordVersionId・guidanceMinutes・guidanceForm・labItemCount・nutritionItemCount・labOrderVersions・nutritionRecordVersions）は、今の書き出しの決まり
/// （DB の列の名前の lowerCamelCase）からの推測 (6)。検査のマスタの版 2026.12.2 が書き出しの目録にあり、書き出しが orders.master_release_unavailable で止まらないことも推測（PR 本文の (8)）。
/// 実装より先に qa が書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "543")]
public sealed class Issue543ExportTests : Issue543Base, IAsyncLifetime
{
    private const string LabItems = "billing_link/submission_lab_item.ndjson";
    private const string NutritionItems = "billing_link/submission_nutrition_item.ndjson";
    private const string Resolutions = "billing_link/manual_resolution.ndjson";
    private const string Submissions = "billing_link/submission.ndjson";
    private readonly List<TargetSite> _targets = [];
    private readonly List<DirectoryInfo> _directories = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories)
        {
            try { directory.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await base.DisposeAsync();
    }

    /// <summary>準備の医師・診療科の対応表を、対応表の権限を持つ管理者が作ったものにする（取り込みは時点の権限を確かめる。Issue554 と同じ）。</summary>
    protected override async Task OnReceptionSetUpAsync(Setup setup)
    {
        await base.OnReceptionSetUpAsync(setup);
        var (_, admin) = await AdminOfAsync(setup);
        await ScalarAdminAsync("UPDATE billing_link.physician_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
        await ScalarAdminAsync("UPDATE billing_link.department_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
    }

    /// <summary>
    /// X：当日の検査2件（HbA1c・空腹時血糖）と「次回の受診時」の指示（LDL。送らない）と栄養指導の記録を送り、空腹時血糖を取消して「直した」を記録した受付。
    /// Y：同じ医療機関の別の患者の、当日の検査と栄養指導の記録。X2：X の患者の別の受付（3日前）の、当日の検査と栄養指導の記録
    /// （X2 は診療日と受付時刻をどちらも3日前にずらす。指導の日時は X2 の受付時刻＝診療日の中）。
    /// </summary>
    private sealed record Ledger(Setup S, Ready543 X, string MdX, Ng543 XNg, Lab543 XNextVisit, Ready543 Y, Ng543 YNg, Lab543 X2Lab, Ng543 X2Ng);

    private async Task<Ledger> SeedAsync(string code, string name, int people)
    {
        var s = await SetUpReceptionAsync(code, name);
        await AdminOfAsync(s);
        await LoginStaffAsync(s.Tenant, "test-user-22", "架空 管理者二", Role.Admin);
        var x = await Ready543Async(setup: s, person: people + 1, labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg), Lab(NextVisit, Ldl)]);
        var xNg = await FinalizedNgAsync(x);
        var md = await SendMdIdAsync(x.X);
        await CancelLabOkAsync(x, x.LabOf(Fpg));
        await FixedAtReceiptOkAsync(x.X, md, "架空のメモ：レセコンで検査を直した");
        var y = await Ready543Async(setup: s, person: people + 2, labs: [Lab(SameDay, Hba1c)]);
        var yNg = await FinalizedNgAsync(y);
        var (x2, x2Lab) = await EarlierEncounterWithLabAsync(s, x.PatientId, 3, Lab(SameDay, Hba1c));
        // 受付時刻も診療日にそろえる（取り込みは「診療日＝受付時刻の東京の日付」を確かめる。reception.service_date_mismatch）
        Assert.Equal(1, await ExecAdminAsync("UPDATE reception.encounter SET accepted_at = accepted_at - interval '3 days' WHERE id = @e", ("e", Guid.Parse(x2))));
        var x2Ng = await FinalizedNgAsync(s, x2, x.PatientId, null);
        return new Ledger(s, x, md, xNg, x.LabOf(Ldl), y, yNg, x2Lab, x2Ng);
    }

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-106")]
    public async Task LN12_a_round_trip_brings_back_the_lab_and_nutrition_items_the_counts_and_the_resolution_copies_unchanged()
    {
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        var folder = await ExportOkAsync(a.S.Tenant);

        Assert.Contains(RowsOf(folder, LabItems), r => (string?)r["labOrderVersionId"] == a.X.LabOf(Hba1c).VersionId && (string?)r["submissionId"] == a.MdX);
        Assert.Contains(RowsOf(folder, NutritionItems), r => (string?)r["recordVersionId"] == a.XNg.VersionId && (string?)r["submissionId"] == a.MdX);
        Assert.Contains(RowsOf(folder, Resolutions), r => r["labOrderVersions"] is JsonArray v && v.Any(x => (string?)x == a.X.LabOf(Hba1c).VersionId));
        Assert.Contains(RowsOf(folder, Resolutions), r => r["nutritionRecordVersions"] is JsonArray v && v.Any(x => (string?)x == a.XNg.VersionId));
        var md = RowsOf(folder, Submissions).Single(r => (string?)r["id"] == a.MdX);
        Assert.Equal(2, (long?)md["labItemCount"]);
        Assert.Equal(1, (long?)md["nutritionItemCount"]);

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, $"検査・栄養指導の明細を持つ書き出しが取り込めない：{output}");
        foreach (var table in new[] { "billing_link.submission", "billing_link.submission_lab_item", "billing_link.submission_nutrition_item", "billing_link.manual_resolution" })
        {
            var sql = $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE tenant_id = @t ORDER BY 1";
            var expected = await TextsAsync(Root.Database, sql, ("t", a.S.Tenant.Id));
            Assert.NotEmpty(expected);
            Assert.Equal(expected, await TextsAsync(target.Database, sql, ("t", a.S.Tenant.Id)));
        }
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN12_a_tenant_with_a_legacy_medical_data_row_with_null_counts_exports_without_legacy_submission_present_and_comes_back_with_null_counts()
    {
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        await MakeLegacyAsync(a.MdX); // #543 の前の形（明細なし・件数 NULL）。所有者の接続で作る

        var destination = Path.Combine(NewDirectory().FullName, "out");
        var (exportExit, exportOutput) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-tenant", a.S.Tenant.Code, destination);
        Assert.True(exportExit == 0, $"件数 NULL の行がある医療機関の書き出しが止まった：{exportOutput}");
        Assert.DoesNotContain("billing_link.legacy_submission_present", exportOutput, StringComparison.Ordinal);
        var md = RowsOf(destination, Submissions).Single(r => (string?)r["id"] == a.MdX);
        Assert.Null(md["labItemCount"]);
        Assert.Null(md["nutritionItemCount"]);

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, destination);

        Assert.True(exit == 0, output);
        Assert.Equal(["NULL|NULL"], await TextsAsync(target.Database,
            "SELECT coalesce(lab_item_count::text, 'NULL') || '|' || coalesce(nutrition_item_count::text, 'NULL') FROM billing_link.submission WHERE tenant_id = @t AND id = @s",
            ("t", a.S.Tenant.Id), ("s", Guid.Parse(a.MdX))));
        Assert.Equal(0, await CountOnAsync(target.Database, "SELECT count(*) FROM billing_link.submission_lab_item WHERE tenant_id = @t", a.S.Tenant.Id));
    }

    // ======================= 細工 =======================

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("lab_item_points_to_another_patients_version", LabItems, "billing_link.lab_item_mismatch")]
    [InlineData("lab_item_points_to_a_version_of_another_encounter", LabItems, "billing_link.lab_item_mismatch")]
    [InlineData("lab_item_points_to_another_tenants_version", LabItems, "reference.missing")]
    [InlineData("lab_item_test_code_rewritten", LabItems, "billing_link.lab_item_mismatch")]
    [InlineData("lab_item_claim_code_rewritten", LabItems, "billing_link.lab_item_mismatch")]
    [InlineData("lab_item_points_to_a_next_visit_version", LabItems, "billing_link.lab_item_mismatch")]
    [InlineData("nutrition_item_points_to_another_patients_version", NutritionItems, "billing_link.nutrition_item_mismatch")]
    [InlineData("nutrition_item_points_to_a_version_of_another_encounter", NutritionItems, "billing_link.nutrition_item_mismatch")]
    [InlineData("nutrition_item_points_to_another_tenants_version", NutritionItems, "reference.missing")]
    [InlineData("nutrition_item_minutes_rewritten", NutritionItems, "billing_link.nutrition_item_mismatch")]
    [InlineData("nutrition_item_form_rewritten", NutritionItems, "billing_link.nutrition_item_mismatch")]
    [InlineData("resolution_lab_copy_points_to_another_patients_version", Resolutions, "billing_link.lab_item_mismatch")]
    [InlineData("resolution_lab_copy_points_to_a_version_of_another_encounter", Resolutions, "billing_link.lab_item_mismatch")]
    [InlineData("resolution_lab_copy_points_to_another_tenants_version", Resolutions, "reference.missing")]
    [InlineData("resolution_nutrition_copy_points_to_another_patients_version", Resolutions, "billing_link.nutrition_item_mismatch")]
    [InlineData("resolution_nutrition_copy_points_to_a_version_of_another_encounter", Resolutions, "billing_link.nutrition_item_mismatch")]
    [InlineData("resolution_nutrition_copy_points_to_another_tenants_version", Resolutions, "reference.missing")]
    [InlineData("legacy_row_with_an_added_lab_item", LabItems, "billing_link.lab_item_mismatch")]
    public async Task LN12_the_import_refuses_lab_and_nutrition_references_that_do_not_match_and_writes_nothing(string tamper, string file, string rule)
    {
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        if (tamper.StartsWith("legacy", StringComparison.Ordinal))
        {
            // 件数 NULL の古い行を作ってから書き出し、その行に明細の行を足す（12.12。古い行には明細がないはずなので食い違い）
            await MakeLegacyAsync(a.MdX);
        }

        var folder = await ExportOkAsync(a.S.Tenant);
        var target = await NewTargetAsync();
        Ledger? c = null;
        if (tamper.Contains("another_tenants", StringComparison.Ordinal))
        {
            c = await SeedAsync("kakuu-03", "架空第三クリニック", 20);
            var (cExit, cOutput) = await ImportAsync(target, await ExportOkAsync(c.S.Tenant));
            Assert.True(cExit == 0, cOutput);
        }

        var cBefore = c is null ? null : await RowsOfTenantAsync(target.Database, c.S.Tenant.Id);
        var xLab = a.X.LabOf(Hba1c);
        (string Id, string VersionId)? otherLab = tamper switch
        {
            _ when tamper.Contains("lab") && tamper.Contains("another_patients") => (a.Y.LabOf(Hba1c).LabOrderId, a.Y.LabOf(Hba1c).VersionId!),
            _ when tamper.Contains("lab") && tamper.Contains("another_encounter") => (a.X2Lab.LabOrderId, a.X2Lab.VersionId!),
            _ when tamper.Contains("lab") && c is not null => (c.X.LabOf(Hba1c).LabOrderId, c.X.LabOf(Hba1c).VersionId!),
            "lab_item_points_to_a_next_visit_version" => (a.XNextVisit.LabOrderId, a.XNextVisit.VersionId!),
            _ => null,
        };
        Ng543? otherNg = tamper switch
        {
            _ when tamper.Contains("nutrition") && tamper.Contains("another_patients") => a.YNg,
            _ when tamper.Contains("nutrition") && tamper.Contains("another_encounter") => a.X2Ng,
            _ when tamper.Contains("nutrition") && c is not null => c.XNg,
            _ => null,
        };

        var tampered = Clone(folder);
        var line = 0;
        Rewrite(tampered, file, rows =>
        {
            if (tamper.StartsWith("legacy", StringComparison.Ordinal))
            {
                var copy = new JsonObject
                {
                    ["submissionId"] = a.MdX, ["submissionKind"] = "medical_data", ["itemNo"] = 1, ["labOrderId"] = xLab.LabOrderId, ["labOrderVersionId"] = xLab.VersionId,
                    ["orderItemNo"] = 1, ["sendTrigger"] = "same_day_order", ["testCode"] = Hba1c, ["testClaimCode"] = "100000001", ["testName"] = LabNames[Hba1c], ["destination"] = "outside",
                };
                rows.Add(copy);
                line = rows.Count;
                return rows;
            }

            int i;
            if (file == LabItems) i = rows.FindIndex(r => (string?)r["labOrderVersionId"] == xLab.VersionId && (string?)r["submissionId"] == a.MdX);
            else if (file == NutritionItems) i = rows.FindIndex(r => (string?)r["recordVersionId"] == a.XNg.VersionId && (string?)r["submissionId"] == a.MdX);
            else if (tamper.Contains("_lab_", StringComparison.Ordinal)) i = rows.FindIndex(r => r["labOrderVersions"] is JsonArray v && v.Any(x => (string?)x == xLab.VersionId));
            else i = rows.FindIndex(r => r["nutritionRecordVersions"] is JsonArray v && v.Any(x => (string?)x == a.XNg.VersionId));
            Assert.True(i >= 0, $"{file} に細工する行がない（場面の作り方の誤り）");
            line = i + 1;
            var row = rows[i];
            switch (tamper)
            {
                case "lab_item_test_code_rewritten":
                    row["testCode"] = Fpg;
                    break;
                case "lab_item_claim_code_rewritten":
                    var claim = (string)row["testClaimCode"]!;
                    row["testClaimCode"] = claim[..8] + (claim[8] == '9' ? '8' : '9');
                    break;
                case "nutrition_item_minutes_rewritten":
                    row["guidanceMinutes"] = (long)row["guidanceMinutes"]! + 1;
                    break;
                case "nutrition_item_form_rewritten":
                    row["guidanceForm"] = (string?)row["guidanceForm"] == "group" ? "individual" : "group";
                    break;
                default:
                    if (file == LabItems)
                    {
                        row["labOrderId"] = otherLab!.Value.Id;
                        row["labOrderVersionId"] = otherLab.Value.VersionId;
                    }
                    else if (file == NutritionItems)
                    {
                        row["recordId"] = otherNg!.RecordId;
                        row["recordVersionId"] = otherNg.VersionId;
                        row["recordVersionNumber"] = otherNg.VersionNumber;
                        row["nutritionRequestId"] = otherNg.RequestId;
                        // 指導の日時も相手の版の値にそろえる（受付ごとに日時が違う。そろえないと日時の食い違いで拒まれ、患者・受付の照らしを確かめたことにならない）
                        row["guidedAt"] = otherNg.GuidedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else if (tamper.Contains("_lab_", StringComparison.Ordinal))
                    {
                        row["labOrderVersions"] = new JsonArray(otherLab!.Value.VersionId);
                    }
                    else
                    {
                        row["nutritionRecordVersions"] = new JsonArray(otherNg!.VersionId);
                    }

                    break;
            }

            return rows;
        });

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイルと行の番号が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountOnAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", a.S.Tenant.Id));
        foreach (var table in new[] { "billing_link.submission", "billing_link.submission_lab_item", "billing_link.submission_nutrition_item", "billing_link.manual_resolution", "patients.patient" })
            Assert.True(await CountOnAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", a.S.Tenant.Id) == 0, $"{tamper}：{table} に行が入った");
        Assert.DoesNotContain(a.X.PatientId, output, StringComparison.Ordinal);
        Assert.DoesNotContain(LabNames[Hba1c], output, StringComparison.Ordinal);
        if (otherLab is not null) Assert.DoesNotContain(otherLab.Value.VersionId, output, StringComparison.Ordinal);
        if (otherNg is not null) Assert.DoesNotContain(otherNg.VersionId, output, StringComparison.Ordinal);
        if (c is not null) Assert.Equal(cBefore!, await RowsOfTenantAsync(target.Database, c.S.Tenant.Id)); // C の台帳は変わらない
    }

    // ======================= 部品 =======================

    private DirectoryInfo NewDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("zero-export-543-");
        _directories.Add(directory);
        return directory;
    }

    private async Task<string> ExportOkAsync(TestTenant tenant)
    {
        var destination = Path.Combine(NewDirectory().FullName, "out");
        var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-tenant", tenant.Code, destination);
        Assert.True(exit == 0, $"書き出しが失敗：{output}");
        return destination;
    }

    private string Clone(string folder)
    {
        var destination = Path.Combine(NewDirectory().FullName, "tampered");
        Copy(folder, destination);
        return destination;

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (var directory in Directory.GetDirectories(from)) Copy(directory, Path.Combine(to, Path.GetFileName(directory)));
        }
    }

    private async Task<TargetSite> NewTargetAsync()
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        Assert.Equal(0, (await TenantExportTestBase.RunAsync(root.Database, "", "--migrate")).Exit);
        return target;
    }

    private static async Task<long> CountOnAsync(TestDatabase db, string sql, Guid tenantId) =>
        long.Parse((await TextsAsync(db, sql, ("t", tenantId))).Single(), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>その医療機関の会計連携の台帳・検査の指示・栄養指導の記録の全行（細工した取り込みの前後で C が変わらないことを見る）。</summary>
    private static async Task<List<string>> RowsOfTenantAsync(TestDatabase db, Guid tenantId)
    {
        var rows = new List<string>();
        var tables = BillingLinkExportCatalog.Tables.Select(t => t.Table).Concat(OrdersExportCatalog.Tables.Select(t => t.Table)).Distinct();
        foreach (var table in tables)
            rows.AddRange(await TextsAsync(db, $"SELECT '{table}' || to_jsonb(t)::text FROM {table} t WHERE tenant_id = @t ORDER BY 1", ("t", tenantId)));
        return rows;
    }
}
