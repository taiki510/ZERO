using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 病名を書き出し・取り込みの範囲に入れたあとの、会計連携の台帳の病名の参照（#554、リスクA、HZ-308・HZ-306）。設計メモ docs/specs/tenant-export.md 16.5 の (C)・16.6・16.9 の3。
/// 実装より先に、実装者とは独立に qa が書いた（実装の PR で Status=Pending を外した。q6 は実装の PR で、PM の申し送り（#554）に従って足した）。
/// 元の台帳は通常の API と模擬の相手で作る（Issue447BillingLinkPrescriptionExportTests と同じ道）。元の病名は未コード化の病名（Issue433BillingLinkExportTests.AddUncodedDiseaseAsync と
/// 同じ形。病名のマスタが要らない）。Issue467Base.SeedDiseaseMasterAsync（目録にない出典の試験のマスタ）は、書き出すと (M) の orders.master_release_unavailable で止まるので使わない（16.9 の3）。
/// 拒んだときの出力の形は Issue447PrescriptionExportTests の Q1 と同じ。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "554")]
public sealed class Issue554BillingLinkDiseaseExportTests : Issue432Base, IAsyncLifetime
{
    private const string DiseaseItems = "billing_link/submission_disease_item.ndjson";
    private const string Resolutions = "billing_link/manual_resolution.ndjson";
    private const string Submissions = "billing_link/submission.ndjson";
    private const string DiseaseNamePrefix = "架空の連携病名";
    private const string ImportPassword = "Kakuu-Pass-Import2026x"; // 取り込んだ管理者を戻すときの新しいパスワード（架空。Issue433 と同じ値）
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

    /// <summary>受付で付けた病名の ID と版1の ID。</summary>
    private sealed record Dz(string DiseaseId, string VersionId);

    /// <summary>
    /// 病名（未コード化）を付けて中途データを送り受理された受付 X と、その送信を「レセコンで直した」の記録（病名の版の一覧を持つ）、
    /// 同じ医療機関の別の患者 Y の病名、X の患者の別の受付 X2 で X の病名を変えた版（受付だけが違う版）。
    /// </summary>
    private sealed record Ledger(Setup S, Ready431 X, string MdX, Dz XDisease, Ready431 Y, Dz YDisease, string X2Encounter, string X2Version);

    private async Task<Ledger> SeedAsync(string code, string name, int people)
    {
        var s = await SetUpReceptionAsync(code, name);
        await AdminOfAsync(s);
        await LoginStaffAsync(s.Tenant, "test-user-22", "架空 管理者二", Role.Admin);
        Dz? xDisease = null;
        Dz? yDisease = null;
        var x = await Ready431Async(setup: s, person: people + 1, beforeFinalize: async (ss, e, p) => xDisease = await AddUncodedDiseaseAsync(ss, e, p, "一"));
        var md = await SendMdIdAsync(x);
        Assert.True(await CountRootAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE tenant_id = @t AND disease_version_id = @v",
            ("t", s.Tenant.Id), ("v", Guid.Parse(xDisease!.VersionId))) == 1, "送った病名の明細がない（場面の作り方の誤り）");
        await CorrectRecordAsync(x, x.RecordVersionId);
        await FixedAtReceiptOkAsync(x, md, "架空のメモ：レセコンで病名を直した");
        Assert.True(await CountRootAsync("SELECT count(*) FROM billing_link.manual_resolution WHERE tenant_id = @t AND @v = ANY (disease_versions)",
            ("t", s.Tenant.Id), ("v", Guid.Parse(xDisease.VersionId))) >= 1, "「直した」の記録が病名の版を持たない（場面の作り方の誤り）");
        var y = await Ready431Async(setup: s, person: people + 2, beforeFinalize: async (ss, e, p) => yDisease = await AddUncodedDiseaseAsync(ss, e, p, "二"));

        // X の患者の別の受付で、X の病名を変える（疑いを外す。版2は受付 X2 で確定する。同じ患者・同じ病名で受付だけが違う版）
        var x2 = await CreateOkAsync(s.Clerk, CreateBody(x.PatientId, s, visitKind: "return", sameDayReason: "架空の理由：再度受付"));
        var changed = await s.Physician.PostAsync($"/api/diseases/{xDisease.DiseaseId}/versions", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = x.PatientId, ["encounterId"] = x2, ["expectedVersionId"] = xDisease.VersionId,
            ["changeKind"] = "updated", ["disease"] = DiseaseBody("一", suspected: false),
        });
        var changedText = await changed.Content.ReadAsStringAsync(Ct);
        Assert.True(changed.StatusCode == HttpStatusCode.Created, $"病名の変更が {(int)changed.StatusCode}: {changedText}");
        return new Ledger(s, x, md, xDisease, y, yDisease!, x2, (string)JsonNode.Parse(changedText)!["versionId"]!);
    }

    private static JsonObject DiseaseBody(string mark, bool suspected = true) => new()
    {
        ["name"] = new JsonObject { ["coded"] = false, ["text"] = $"{DiseaseNamePrefix}{mark}" },
        ["modifiers"] = new JsonArray(),
        ["startedOn"] = "2025-06-01",
        ["suspected"] = suspected,
        ["primary"] = false,
        ["outcome"] = new JsonObject { ["kind"] = "cured", ["on"] = "2025-06-20" },
    };

    /// <summary>受付に未コード化の病名（転帰と転帰日つき）を付けて確定する（Issue433BillingLinkExportTests.AddUncodedDiseaseAsync と同じ形）。</summary>
    private static async Task<Dz> AddUncodedDiseaseAsync(Setup s, string encounterId, string patientId, string mark)
    {
        var response = await s.Physician.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["disease"] = DiseaseBody(mark),
        });
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"病名を付けるのが {(int)response.StatusCode}: {text}");
        var json = JsonNode.Parse(text)!;
        return new Dz((string)json["diseaseId"]!, (string)json["versionId"]!);
    }

    // ======================= 往復（16.9 の3） =======================

    [Fact]
    [Trait("Req", "#554-1")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_RoundTrip_SentDiseaseItemsAndResolutionsSurviveAndAreNotExternalReferences()
    {
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        var folder = await ExportOkAsync(a.S.Tenant);

        // 送った病名の明細と「直した」の記録が書き出しに入り、病名を指す参照は範囲の外の参照の一覧から外れる（16.6）
        Assert.Contains(RowsOf(folder, DiseaseItems), r => (string?)r["diseaseVersionId"] == a.XDisease.VersionId && (string?)r["diseaseId"] == a.XDisease.DiseaseId);
        Assert.Contains(RowsOf(folder, Resolutions), r => r["diseaseVersions"] is JsonArray versions && versions.Any(v => (string?)v == a.XDisease.VersionId));
        var external = ManifestOf(folder)["externalReferences"]!.AsArray();
        Assert.DoesNotContain(external, r => (string?)r!["target"] is "orders.disease" or "orders.disease_version");
        Assert.DoesNotContain(external, r => (string?)r!["field"] is "diseaseId" or "diseaseVersionId" or "diseaseVersions");

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, $"病名の明細・「直した」の記録を持つ書き出しが取り込めない：{output}");
        foreach (var table in new[] { "billing_link.submission_disease_item", "billing_link.manual_resolution", "orders.disease", "orders.disease_version" })
        {
            var sql = $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE tenant_id = @t ORDER BY 1";
            var expected = await TextsAsync(Root.Database, sql, ("t", a.S.Tenant.Id));
            Assert.NotEmpty(expected);
            Assert.Equal(expected, await TextsAsync(target.Database, sql, ("t", a.S.Tenant.Id)));
        }
    }

    /// <summary>
    /// 病名の明細を持つ受理済みの受付の台帳の本文（送った後に変わった印を含む）が、取り込み先でも元と同じ（#575 の臨床安全のレビューの推奨2。HZ-306）。
    /// 病名が範囲の外だった版8以下では、取り込み先で病名の版が見えないので印が変わりうる（害は、正しい中途データを消して送り直す案内。HZ-306 の残り）。
    /// 実装の PR で足した（受入試験ではない）。版7の取り込みで本文が変わることも見て、この比べ方が印の違いを拾えることを確かめる。
    /// </summary>
    [Fact]
    [Trait("Req", "#554-1")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_RoundTrip_AcceptedVisitWithDiseaseItemsShowsTheSameLedgerInTheTarget()
    {
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        var path = $"{Enc}/{a.X.EncounterId}/billing-submissions";
        var expected = await BodyOkAsync(a.S.Clerk, path);
        var folder = await ExportOkAsync(a.S.Tenant);

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, output);
        Assert.Equal(expected, await BodyOkAsync(await RestoreClerkAsync(target, a.S.Tenant), path));

        var old = Clone(folder);
        Issue554DiseaseExportTests.MakeVersion7(old);
        var oldTarget = await NewTargetAsync();
        var (oldExit, oldOutput) = await ImportAsync(oldTarget, old);
        Assert.True(oldExit == 0, oldOutput);
        Assert.NotEqual(expected, await BodyOkAsync(await RestoreClerkAsync(oldTarget, a.S.Tenant), path));
    }

    /// <summary>
    /// 取り込み先で、取り込んだ管理者2人（test-user-21・22）を運用者の口で戻し、医事職員（test-user-01）を再設定と二要素の登録（別々の管理者）で再発行してログインする
    /// （tenant-export.md 6.3節の手順。Issue433BillingLinkExportTests.RestoreClerkAsync と同じ形）。
    /// </summary>
    private async Task<Browser> RestoreClerkAsync(TargetSite target, TestTenant tenant)
    {
        var admin1 = await ReissueLoginAsync(target, tenant, "test-user-21", "架空 管理者");
        var admin2 = await ReissueLoginAsync(target, tenant, "test-user-22", "架空 管理者二");
        using var reset = await admin1.PostAsync(AuthApi.AdminResetPassword("test-user-01"), new { identityVerificationMethod = "窓口で確認（試験）" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var resetCode = (await JsonOf(reset))!["resetCode"]!.GetValue<string>();
        using var enrol = await admin2.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/test-user-01", AuthApi.EnrollSecondFactorBody);
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        var user = new TestUser(tenant, "test-user-01", "架空 事務一", resetCode, Base32Decode((string)(await JsonOf(enrol))!["secret"]!), IsAdmin: false);
        var clerk = target.NewBrowser();
        using (var first = await clerk.LoginAsync(user, Clock.GetUtcNow(), password: resetCode))
            Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode); // 仮のパスワード：変えるまで使えない
        using (var choose = await clerk.PostAsync(AuthApi.ChangePassword, new { currentPassword = resetCode, newPassword = NewOne }))
            Assert.Equal(HttpStatusCode.NoContent, choose.StatusCode);
        return clerk;
    }

    private async Task<Browser> ReissueLoginAsync(TargetSite target, TestTenant tenant, string userId, string displayName)
    {
        var (exit, output, secret) = await ReissueAsync(target, tenant.Code, userId, ImportPassword);
        Assert.True(exit == 0, output);
        var browser = target.NewBrowser();
        using var login = await browser.LoginAsync(new TestUser(tenant, userId, displayName, ImportPassword, secret!, IsAdmin: true), Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return browser;
    }

    // ======================= 細工（16.5 の (C)。16.9 の3の (q1)〜(q5)・(p4)(p5)） =======================

    [Theory]
    [Trait("Req", "#554-3")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-306")]
    [InlineData("q1_disease_item_points_to_another_patients_version", DiseaseItems, "billing_link.disease_item_mismatch")]
    [InlineData("q2_disease_item_points_to_a_version_of_another_encounter", DiseaseItems, "billing_link.disease_item_mismatch")]
    [InlineData("q3_disease_item_claim_code_rewritten", DiseaseItems, "billing_link.disease_item_mismatch")]
    [InlineData("q4_same_version_twice_in_one_submission", DiseaseItems, "value.duplicate")]
    [InlineData("q5_resolution_points_to_another_patients_version", Resolutions, "billing_link.disease_item_mismatch")]
    [InlineData("q6_resolution_points_to_a_version_of_another_encounter", Resolutions, "billing_link.disease_item_mismatch")]
    [InlineData("p4_disease_item_points_to_another_tenants_version", DiseaseItems, "reference.missing")]
    [InlineData("p5_resolution_points_to_another_tenants_version", Resolutions, "reference.missing")]
    public async Task BillingLink_Import_RefusesDiseaseReferencesThatDoNotMatchTheVersion(string tamper, string file, string rule)
    {
        // 「見えない」（別の医療機関の版）は reference.missing、「見えるが違う」（同じ医療機関の別の患者・別の受付の版、送った値の食い違い）は disease_item_mismatch（16.5 の (C)）。
        // 符号を分けて照らすので、Orders の口 IPortableDiseaseCheck が別の医療機関の版を返してしまうと、p4・p5 が mismatch に変わって落ちる
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        var folder = await ExportOkAsync(a.S.Tenant);
        var target = await NewTargetAsync();
        Ledger? c = null;
        if (tamper.StartsWith('p'))
        {
            c = await SeedAsync("kakuu-03", "架空第三クリニック", 20);
            var (cExit, cOutput) = await ImportAsync(target, await ExportOkAsync(c.S.Tenant));
            Assert.True(cExit == 0, cOutput);
        }

        var cBefore = c is null ? null : await RowsOfTenantAsync(target.Database, c.S.Tenant.Id);
        var other = tamper switch
        {
            "q1_disease_item_points_to_another_patients_version" or "q5_resolution_points_to_another_patients_version" => a.YDisease,
            "q2_disease_item_points_to_a_version_of_another_encounter" or "q6_resolution_points_to_a_version_of_another_encounter" => new Dz(a.XDisease.DiseaseId, a.X2Version),
            _ when c is not null => c.XDisease,
            _ => null,
        };
        var tampered = Clone(folder);
        var line = 0;
        Rewrite(tampered, file, rows =>
        {
            var i = file == DiseaseItems
                ? rows.FindIndex(r => (string?)r["diseaseVersionId"] == a.XDisease.VersionId && (string?)r["submissionId"] == a.MdX)
                : rows.FindIndex(r => r["diseaseVersions"] is JsonArray versions && versions.Any(v => (string?)v == a.XDisease.VersionId));
            Assert.True(i >= 0, $"{file} に病名を指す行がない（場面の作り方の誤り）");
            line = i + 1;
            switch (tamper)
            {
                case "q3_disease_item_claim_code_rewritten":
                    rows[i]["diseaseClaimCode"] = (string?)rows[i]["diseaseClaimCode"] == "8800001" ? "8800002" : "8800001";
                    break;
                case "q4_same_version_twice_in_one_submission":
                    {
                        // 同じ送信の中に、同じ版の行をもう1つ（明細の番号は次の番号）足す。送信の行の病名の件数も合わせる（件数の食い違いで先に拒まれないように）
                        var copy = rows[i].DeepClone().AsObject();
                        var next = rows.Where(r => (string?)r["submissionId"] == a.MdX).Max(r => (long)r["itemNo"]!) + 1;
                        copy["itemNo"] = next;
                        var at = rows.FindLastIndex(r => (string?)r["submissionId"] == a.MdX) + 1;
                        rows.Insert(at, copy);
                        line = at + 1;
                        break;
                    }

                default:
                    if (file == DiseaseItems)
                    {
                        rows[i]["diseaseId"] = other!.DiseaseId;
                        rows[i]["diseaseVersionId"] = other.VersionId;
                        if (tamper.StartsWith("q2", StringComparison.Ordinal))
                            rows[i]["suspected"] = false; // 送った値も X2 の版にそろえ、受付だけが違う形にする（HZ-308 の処方の推奨1を病名では最初から置く）
                    }
                    else
                    {
                        rows[i]["diseaseVersions"] = new JsonArray(other!.VersionId);
                    }

                    break;
            }

            return rows;
        });
        if (tamper.StartsWith("q4", StringComparison.Ordinal))
            Rewrite(tampered, Submissions, rows =>
            {
                var s = rows.Single(r => (string?)r["id"] == a.MdX);
                s["diseaseItemCount"] = (long)s["diseaseItemCount"]! + 1;
                return rows;
            });

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains($"{file} の {line} 行目", StringComparison.Ordinal), $"{tamper}：ファイルと行の番号が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountOnAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", a.S.Tenant.Id));
        foreach (var table in new[] { "orders.disease", "orders.disease_version", "billing_link.submission", "billing_link.submission_disease_item", "billing_link.manual_resolution", "patients.patient" })
            Assert.True(await CountOnAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", a.S.Tenant.Id) == 0, $"{tamper}：{table} に行が入った");
        Assert.DoesNotContain(a.X.PatientId, output, StringComparison.Ordinal);
        Assert.DoesNotContain(DiseaseNamePrefix, output, StringComparison.Ordinal);
        if (other is not null) Assert.DoesNotContain(other.VersionId, output, StringComparison.Ordinal);
        if (c is not null) Assert.Equal(cBefore!, await RowsOfTenantAsync(target.Database, c.S.Tenant.Id)); // C の病名・台帳・マスタは変わらない
    }

    // ======================= 古い版（16.6。形の版7の書き出しで、明細が病名を指す） =======================

    [Fact]
    [Trait("Req", "#554-5")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-310")]
    public async Task BillingLink_Import_Version7WithDiseaseItemsReportsDiseasesNotInExportWithOnlyACount()
    {
        var a = await SeedAsync("kakuu-01", "架空第一クリニック", 0);
        var old = Clone(await ExportOkAsync(a.S.Tenant));
        Issue554DiseaseExportTests.MakeVersion7(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.Contains("orders.disease_not_in_export", output, StringComparison.Ordinal);
        var notice = output.Split('\n').SingleOrDefault(l => l.Contains("billing_link.disease_not_in_export", StringComparison.Ordinal));
        Assert.True(notice is not null, $"billing_link.disease_not_in_export の知らせがない（出力：{output}）");
        Assert.Matches(new Regex(@"\d"), notice); // 件数
        foreach (var id in new[] { a.XDisease.DiseaseId, a.XDisease.VersionId, a.YDisease.DiseaseId, a.YDisease.VersionId, a.X2Version, a.X.PatientId })
            Assert.DoesNotContain(id, output, StringComparison.Ordinal); // 件数だけで、病名・版・患者の ID は出さない
        Assert.DoesNotContain(DiseaseNamePrefix, output, StringComparison.Ordinal);
        Assert.Equal(0, await CountOnAsync(target.Database, "SELECT count(*) FROM orders.disease WHERE tenant_id = @t", a.S.Tenant.Id));
        Assert.True(await CountOnAsync(target.Database, "SELECT count(*) FROM billing_link.submission_disease_item WHERE tenant_id = @t", a.S.Tenant.Id) > 0); // 明細は範囲の外の参照のまま入る
    }

    // ======================= 部品 =======================

    private DirectoryInfo NewDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("zero-export-554-");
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

    private Task<long> CountRootAsync(string sql, params (string Name, object Value)[] parameters) =>
        CountOnAsync(Root.Database, sql, parameters);

    private static async Task<long> CountOnAsync(TestDatabase db, string sql, Guid tenantId) =>
        await CountOnAsync(db, sql, ("t", tenantId));

    private static async Task<long> CountOnAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters) =>
        long.Parse((await TextsAsync(db, sql, parameters)).Single(), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>その医療機関の処方・病名・マスタ・会計連携の台帳の全行（細工した取り込みの前後で C が変わらないことを見る）。</summary>
    private static async Task<List<string>> RowsOfTenantAsync(TestDatabase db, Guid tenantId)
    {
        var rows = new List<string>();
        var tables = OrdersExportCatalog.Tables.Select(t => t.Table).Concat(OrdersExportCatalog.MasterTables).Concat(BillingLinkExportCatalog.Tables.Select(t => t.Table))
            .Concat(["orders.disease", "orders.disease_content", "orders.disease_content_modifier", "orders.disease_version"]).Distinct();
        foreach (var table in tables)
            rows.AddRange(await TextsAsync(db, $"SELECT '{table}' || to_jsonb(t)::text FROM {table} t WHERE tenant_id = @t ORDER BY 1", ("t", tenantId)));
        return rows;
    }
}
