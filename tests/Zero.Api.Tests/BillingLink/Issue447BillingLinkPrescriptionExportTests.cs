using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 処方を書き出し・取り込みの範囲に入れたあとの、会計連携の台帳の処方の参照（#447、リスクA、HZ-308・HZ-306）。設計メモ docs/specs/tenant-export.md 15.5 の (C)・15.9 の4(o11)(p3)・5(ii)。
/// 実装より先に、実装者とは独立に qa が書いた（実装の前なので落ちる。実装の PR で Status=Pending を外す）。
/// 元の台帳は通常の API と模擬の相手で作る（Issue433BillingLinkExportTests と同じ道。マスタは #447 から埋め込みの目録の 2026.12.3。<see cref="Issue430Base.SeedMastersAsync"/>）。
/// 拒んだときの出力の形は Issue447PrescriptionExportTests の Q1 と同じ推測。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "447")]
[Trait("Status", "Pending")]
public sealed class Issue447BillingLinkPrescriptionExportTests : Issue432Base, IAsyncLifetime
{
    private const string DrugItems = "billing_link/submission_drug_item.ndjson";
    private const string Resolutions = "billing_link/manual_resolution.ndjson";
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

    /// <summary>準備の医師・診療科の対応表を、対応表の権限を持つ管理者が作ったものにする（取り込みは時点の権限を確かめる。Issue433 と同じ）。</summary>
    protected override async Task OnReceptionSetUpAsync(Setup setup)
    {
        await base.OnReceptionSetUpAsync(setup);
        var (_, admin) = await AdminOfAsync(setup);
        await ScalarAdminAsync("UPDATE billing_link.physician_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
        await ScalarAdminAsync("UPDATE billing_link.department_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
    }

    /// <summary>
    /// 中途データ（処方の明細）を送って受理された受付 X と、その送信を「レセコンで直した」の記録（処方の版の一覧を持つ）、同じ医療機関の別の患者 Y の確定した処方。
    /// </summary>
    private sealed record Ledger(Setup S, Ready431 X, string MdX, Ready431 Y);

    private async Task<Ledger> SeedAsync(string code, string name, int people)
    {
        var s = await SetUpReceptionAsync(code, name);
        await AdminOfAsync(s);
        await LoginStaffAsync(s.Tenant, "test-user-22", "架空 管理者二", Role.Admin);
        var x = await Ready431Async(setup: s, person: people + 1, prescriptions: m => [[OnceLine(m)], [TimedLine(m)]]);
        var md = await SendMdIdAsync(x);
        await CorrectRecordAsync(x, x.RecordVersionId);
        await FixedAtReceiptOkAsync(x, md, "架空のメモ：レセコンで数量を直した");
        var y = await Ready431Async(setup: s, person: people + 2);
        return new Ledger(s, x, md, y);
    }

    // ======================= 4(o11)(p3)：明細と「直した」の記録の処方の参照 =======================

    [Theory]
    [Trait("Req", "#447-3")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-306")]
    [InlineData("o11_drug_item_points_to_another_patients_version", DrugItems, "billing_link.drug_item_prescription_mismatch")]
    [InlineData("o11_resolution_points_to_another_patients_version", Resolutions, "billing_link.drug_item_prescription_mismatch")]
    [InlineData("p3_drug_item_points_to_another_tenants_version", DrugItems, "reference.missing")]
    [InlineData("p3_resolution_points_to_another_tenants_version", Resolutions, "reference.missing")]
    public async Task BillingLink_Import_RefusesPrescriptionReferencesOfAnotherPatientOrTenant(string tamper, string file, string rule)
    {
        // 「見えない」（別の医療機関の版）は reference.missing、「見えるが違う」（同じ医療機関の別の患者の版）は drug_item_prescription_mismatch（15.5 の (C)）。
        // 符号を分けて照らすので、Orders の口 IPortablePrescriptionCheck が別の医療機関の版を返してしまうと、p3 が mismatch に変わって落ちる
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        var folder = await ExportOkAsync(a.S.Tenant);
        var target = await NewTargetAsync();
        Ledger? c = null;
        if (tamper.StartsWith("p3", StringComparison.Ordinal))
        {
            c = await SeedAsync("kakuu-03", "架空第三クリニック", 20);
            var (cExit, cOutput) = await ImportAsync(target, await ExportOkAsync(c.S.Tenant));
            Assert.True(cExit == 0, cOutput);
        }

        var cBefore = c is null ? null : await RowsOfTenantAsync(target.Database, c.S.Tenant.Id);
        var (otherRx, otherVersion) = c is null
            ? (a.Y.R.Prescriptions[0].PrescriptionId, a.Y.R.Prescriptions[0].VersionId)
            : (c.X.R.Prescriptions[0].PrescriptionId, c.X.R.Prescriptions[0].VersionId);
        var tampered = Clone(folder);
        var line = 0;
        Rewrite(tampered, file, rows =>
        {
            var i = file == DrugItems
                ? rows.FindIndex(r => (string?)r["prescriptionVersionId"] == a.X.R.Prescriptions[0].VersionId && (long)r["lineNo"]! == 1)
                : rows.FindIndex(r => r["prescriptionVersions"] is JsonArray { Count: > 0 });
            Assert.True(i >= 0, $"{file} に処方を指す行がない（場面の作り方の誤り）");
            line = i + 1;
            if (file == DrugItems)
            {
                rows[i]["prescriptionId"] = otherRx;
                rows[i]["prescriptionVersionId"] = otherVersion;
            }
            else
            {
                rows[i]["prescriptionVersions"] = new JsonArray(otherVersion);
            }

            return rows;
        });

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイルと行の番号が出ない（出力：{output}）");
        Assert.Equal(0, await CountOnAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", a.S.Tenant.Id));
        foreach (var table in new[] { "orders.prescription", "orders.prescription_version", "billing_link.submission", "billing_link.manual_resolution", "patients.patient" })
            Assert.True(await CountOnAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", a.S.Tenant.Id) == 0, $"{tamper}：{table} に行が入った");
        Assert.DoesNotContain(a.X.PatientId, output, StringComparison.Ordinal);
        Assert.DoesNotContain(otherVersion, output, StringComparison.Ordinal);
        if (c is not null) Assert.Equal(cBefore!, await RowsOfTenantAsync(target.Database, c.S.Tenant.Id)); // C の処方・台帳・マスタは変わらない
    }

    // ======================= 5(ii)：古い版の書き出しで、明細が処方を指す =======================

    [Fact]
    [Trait("Req", "#447-1")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-310")]
    public async Task BillingLink_Import_OldFormatWithDrugItemsReportsPrescriptionsNotInExportWithOnlyACount()
    {
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        var old = Clone(await ExportOkAsync(a.S.Tenant));
        Issue345FormatVersionTests.MakeVersion6(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.Contains("orders.not_in_export", output, StringComparison.Ordinal);
        var notice = output.Split('\n').SingleOrDefault(l => l.Contains("billing_link.prescription_not_in_export", StringComparison.Ordinal));
        Assert.True(notice is not null, $"billing_link.prescription_not_in_export の知らせがない（出力：{output}）");
        Assert.Matches(new Regex(@"\d"), notice); // 件数（Q5）
        foreach (var id in a.X.R.Prescriptions.SelectMany(p => new[] { p.PrescriptionId, p.VersionId }))
            Assert.DoesNotContain(id, output, StringComparison.Ordinal); // 件数だけで、処方・版の ID は出さない
        Assert.Equal(0, await CountOnAsync(target.Database, "SELECT count(*) FROM orders.prescription WHERE tenant_id = @t", a.S.Tenant.Id));
        Assert.True(await CountOnAsync(target.Database, "SELECT count(*) FROM billing_link.submission_drug_item WHERE tenant_id = @t", a.S.Tenant.Id) > 0); // 明細は範囲の外の参照のまま入る
    }

    // ======================= 部品 =======================

    private DirectoryInfo NewDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("zero-export-447-");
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

    /// <summary>その医療機関の処方・マスタ・会計連携の台帳の全行（細工した取り込みの前後で C が変わらないことを見る）。</summary>
    private static async Task<List<string>> RowsOfTenantAsync(TestDatabase db, Guid tenantId)
    {
        var rows = new List<string>();
        var tables = OrdersExportCatalog.Tables.Select(t => t.Table).Concat(OrdersExportCatalog.MasterTables).Concat(BillingLinkExportCatalog.Tables.Select(t => t.Table));
        foreach (var table in tables)
            rows.AddRange(await TextsAsync(db, $"SELECT '{table}' || to_jsonb(t)::text FROM {table} t WHERE tenant_id = @t ORDER BY 1", ("t", tenantId)));
        return rows;
    }
}
