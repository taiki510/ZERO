using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.Orders.MasterFiles;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// マスタの読み込みと切り替え（#1668 の実装A）の、DB を使う受入テストの共通部分。コマンドの呼び方と、置いた前提（L1〜L4）は Issue1668MasterCommands.cs。
/// 「何も変わらない」は、表の名前を書き並べず、全部のモジュールの全部の表を前後で比べる（設計メモ 13.2節）。
/// </summary>
public abstract class Issue1668TestBase : Issue532LabTestBase
{
    private protected static readonly string[] Kinds = ["disease", "drug", "lab", "usage"];

    /// <summary>失敗を起こすトリガーの例外の目印。出力に出てはならない。</summary>
    private const string FailureText = "架空の例外の本文ZQ1668";

    private protected IReadOnlyDictionary<string, string?> Connections() =>
        new Dictionary<string, string?> { ["Zero"] = Root.Database.ConnectionString, ["ZeroMigration"] = Root.Database.OwnerConnectionString };

    private protected Task<MasterRun> RunAsync(TypedLines input, params string[] args) => MasterCommand.RunAsync(Connections(), input, args);

    /// <summary>読み込む。<paramref name="typed"/> は打ち直す版（既定は見本の1つ目の版）。</summary>
    private protected Task<MasterRun> LoadAsync(TestTenant tenant, string path, string typed = FirstVersion) => RunAsync(new TypedLines(typed), MasterCommand.Load, tenant.Code, path);

    private protected async Task<MasterRun> LoadOkAsync(TestTenant tenant, string path, string typed = FirstVersion) => (await LoadAsync(tenant, path, typed)).AssertExit(0, "--load-master");

    /// <summary>その場で作ったファイルを読み込む。版の文字はファイルのもの。</summary>
    private protected async Task<MasterRun> LoadJsonOkAsync(TestTenant tenant, JsonObject json)
    {
        using var folder = new MasterFolder();
        return await LoadOkAsync(tenant, folder.Write("master.json", json), (string)json["version"]!);
    }

    private protected Task<MasterRun> UseAsync(TestTenant tenant, string kind, string version, TypedLines input) => RunAsync(input, MasterCommand.Use, tenant.Code, kind, Source, version);

    private protected async Task<MasterRun> UseOkAsync(TestTenant tenant, string kind, string version, params string[] more) =>
        (await UseAsync(tenant, kind, version, new TypedLines([version, .. more]))).AssertExit(0, $"--use-master {kind} {version}");

    private protected Task<MasterRun> DiffAsync(TestTenant tenant, string kind, string version) => RunAsync(new TypedLines(), MasterCommand.Diff, tenant.Code, kind, Source, version);

    /// <summary>見本の4種のマスタ（薬・用法、病名・修飾語、検査）を読み込む。</summary>
    private protected async Task LoadSamplesAsync(TestTenant tenant)
    {
        foreach (var file in new[] { Drugs, Diseases, LabTests }) await LoadOkAsync(tenant, PathOf(file));
    }

    // ---- DB の全体 ----

    private protected Task<SortedDictionary<string, List<string>>> EverythingAsync() => Issue1634ImportRetryTestBase.WholeDatabaseAsync(Root.Database);

    private protected async Task AssertUnchangedSinceAsync(SortedDictionary<string, List<string>> before, string because) =>
        Issue1634ImportRetryTestBase.AssertNothingChanged(before, await EverythingAsync(), because);

    /// <summary>その医療機関の行だけ（tenant_id の列の値で選ぶ）。別の医療機関が変わらないことを見る。</summary>
    private protected static SortedDictionary<string, List<string>> Of(SortedDictionary<string, List<string>> everything, Guid tenant) =>
        new(everything.ToDictionary(t => t.Key, t => t.Value.Where(r => r.Contains(tenant.ToString("D"), StringComparison.Ordinal)).ToList()), StringComparer.Ordinal);

    // ---- マスタの版と行 ----

    /// <summary>版（種類|出典|版|要約値）。</summary>
    private protected Task<List<string>> ReleasesAsync(TestTenant tenant) =>
        TextsAsync("SELECT kind || '|' || source || '|' || version || '|' || content_sha256 FROM orders.master_release WHERE tenant_id = @t ORDER BY 1", ("t", tenant.Id));

    /// <summary>種類ごとの今の版（種類 → 出典|版）。</summary>
    private protected async Task<Dictionary<string, string>> CurrentAsync(TestTenant tenant) =>
        (await TextsAsync("""
            SELECT c.kind || '=' || r.source || '|' || r.version FROM orders.master_current c JOIN orders.master_release r ON r.tenant_id = c.tenant_id AND r.id = c.release_id
            WHERE c.tenant_id = @t ORDER BY 1
            """, ("t", tenant.Id))).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[1], StringComparer.Ordinal);

    private protected async Task<Guid> ReleaseIdAsync(TestTenant tenant, string kind, string version, string source = Source) =>
        await ScalarAdminAsync("SELECT id FROM orders.master_release WHERE tenant_id = @t AND kind = @k AND source = @s AND version = @v", ("t", tenant.Id), ("k", kind), ("s", source), ("v", version)) as Guid?
        ?? throw new Xunit.Sdk.XunitException($"版 {kind} {source} {version} がない");

    /// <summary>版だけがあって今の版のない種類がない（6.1節。書き出しが取り込めなくなる形を作らない）。</summary>
    private protected async Task AssertEveryKindWithAReleaseHasACurrentOneAsync(string because) =>
        Assert.True(0 == await CountAsync("""
            SELECT count(*) FROM orders.master_release r
            WHERE NOT EXISTS (SELECT 1 FROM orders.master_current c WHERE c.tenant_id = r.tenant_id AND c.kind = r.kind)
            """), $"{because}：版はあるのに、今の版のない種類がある");

    /// <summary>1つの版の全部の行（項目の値をすべて並べたもの）。</summary>
    private protected Task<List<string>> RowsAsync(Guid release) => TextsAsync("""
        SELECT x FROM (
          SELECT concat_ws('|', 'drug', code, name, name_kana, product_unit, coalesce(trim_scale(strength_amount)::text, '-'), coalesce(strength_unit, '-'), route, available::text, coalesce(claim_code, '-')) AS x
            FROM orders.drug WHERE release_id = @r
          UNION ALL SELECT concat_ws('|', 'unit', drug_code, unit_code, unit_label, substance, decimals) FROM orders.drug_unit WHERE release_id = @r
          UNION ALL SELECT concat_ws('|', 'total', drug_code, unit_code, unit_label, decimals) FROM orders.drug_total_unit WHERE release_id = @r
          UNION ALL SELECT concat_ws('|', 'usage', code, name, array_to_string(timings, ','), coalesce(times_per_day::text, '-'), duration_kind, available::text) FROM orders.usage WHERE release_id = @r
          UNION ALL SELECT concat_ws('|', 'disease', code, claim_code, name, name_kana, available::text) FROM orders.disease_master WHERE release_id = @r
          UNION ALL SELECT concat_ws('|', 'modifier', code, claim_code, name, name_kana, position, available::text) FROM orders.disease_modifier_master WHERE release_id = @r
          UNION ALL SELECT concat_ws('|', 'lab', code, coalesce(claim_code, '-'), name, name_kana, specimen, available::text) FROM orders.lab_test WHERE release_id = @r) rows
        """, ("r", release));

    /// <summary>ファイルに書いてあるとおりなら、1つの版が持つはずの行（<see cref="RowsAsync"/> と同じ並べ方）。</summary>
    private protected static List<string> RowsOfFile(JsonObject file, string kind)
    {
        static string S(JsonNode? n) => n is null ? "-" : n.GetValueKind() is System.Text.Json.JsonValueKind.String ? (string)n! : n.ToJsonString();
        static string Amount(JsonNode? strength) =>
            strength is null ? "-" : (decimal.Parse((string)strength["amount"]!, CultureInfo.InvariantCulture) / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
        IEnumerable<JsonObject> Items(string group) => file[group]?.AsArray().Select(x => x!.AsObject()) ?? [];
        var rows = new List<string>();
        switch (kind)
        {
            case "drug":
                foreach (var d in Items("drugs"))
                {
                    rows.Add(string.Join('|', "drug", S(d["code"]), S(d["name"]), S(d["nameKana"]), S(d["productUnit"]), Amount(d["strength"]), S(d["strength"]?["unit"]), S(d["route"]), S(d["available"]), S(d["claimCode"])));
                    rows.AddRange(d["units"]!.AsArray().Select(u => string.Join('|', "unit", S(d["code"]), S(u!["code"]), S(u["label"]), S(u["substance"]), S(u["decimals"]))));
                    rows.AddRange((d["totalUnits"]?.AsArray() ?? []).Select(u => string.Join('|', "total", S(d["code"]), S(u!["code"]), S(u["label"]), S(u["decimals"]))));
                }

                break;
            case "usage":
                rows.AddRange(Items("usages").Select(u => string.Join('|', "usage", S(u["code"]), S(u["name"]), string.Join(',', u["timings"]!.AsArray().Select(t => (string)t!)), S(u["timesPerDay"]), S(u["durationKind"]), S(u["available"]))));
                break;
            case "disease":
                rows.AddRange(Items("diseases").Select(d => string.Join('|', "disease", S(d["code"]), S(d["claimCode"]), S(d["name"]), S(d["nameKana"]), S(d["available"]))));
                rows.AddRange(Items("modifiers").Select(d => string.Join('|', "modifier", S(d["code"]), S(d["claimCode"]), S(d["name"]), S(d["nameKana"]), S(d["position"]), S(d["available"]))));
                break;
            default:
                rows.AddRange(Items("labTests").Select(l => string.Join('|', "lab", S(l["code"]), S(l["claimCode"]), S(l["name"]), S(l["nameKana"]), S(l["specimen"]), S(l["available"]))));
                break;
        }

        return rows;
    }

    /// <summary>ファイルの中の全部の版が、要約値も行の値も、ファイルに書いてあるとおりに入っている。</summary>
    private protected async Task AssertRowsMatchTheFileAsync(TestTenant tenant, string text, string because = "")
    {
        var file = JsonNode.Parse(text)!.AsObject();
        var (source, version) = ((string)file["source"]!, (string)file["version"]!);
        foreach (var (kind, digest) in Digests(text).Where(d => !(d.Key is "drug" && file["drugs"] is null) && !(d.Key is "usage" && file["usages"] is null)))
        {
            var id = await ReleaseIdAsync(tenant, kind, version, source);
            Assert.Equal($"{digest}|{(string)file["publishedOn"]!}", (string?)await ScalarAdminAsync("SELECT content_sha256 || '|' || published_on FROM orders.master_release WHERE id = @r", ("r", id)));
            var (expected, actual) = (RowsOfFile(file, kind), await RowsAsync(id));
            Assert.NotEmpty(expected);
            Assert.True(expected.Order(StringComparer.Ordinal).SequenceEqual(actual.Order(StringComparer.Ordinal), StringComparer.Ordinal),
                $"{because} {kind}：ファイルと行が違う。ファイルだけ：{string.Join(" ／ ", expected.Except(actual))}、DB だけ：{string.Join(" ／ ", actual.Except(expected))}");
        }
    }

    // ---- 監査（6.3節） ----

    /// <summary>マスタの操作の監査（符号|対象の種類|対象|行為者|結果）。連鎖の番号の順。</summary>
    private protected Task<List<string>> MasterAuditAsync(TestTenant tenant) => TextsAsync("""
        SELECT concat_ws('|', action, target_type, target_id, actor_kind, outcome) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'master\_%' ORDER BY chain_seq
        """, ("t", tenant.Id));

    private protected static string Audited(string action, Guid release) => $"{action}|order_master_release|{release:D}|system|succeeded";

    // ---- 途中の失敗 ----

    /// <summary>この DB でだけ、表への追加・更新を拒む（途中で止まった場合）。<paramref name="when"/> は plpgsql の条件。</summary>
    private protected Task BreakAsync(string table, string when = "true") => ExecuteAdminAsync($"""
        CREATE FUNCTION public.issue1668_fail() RETURNS trigger LANGUAGE plpgsql AS $f$
        BEGIN IF {when} THEN RAISE EXCEPTION '{FailureText}'; END IF; RETURN NEW; END $f$;
        CREATE TRIGGER issue1668_fail BEFORE INSERT OR UPDATE ON {table} FOR EACH ROW EXECUTE FUNCTION public.issue1668_fail();
        """);

    private protected Task RepairAsync() => ExecuteAdminAsync("DROP FUNCTION public.issue1668_fail() CASCADE");

    private protected static void AssertNoExceptionText(MasterRun run)
    {
        Assert.DoesNotContain(FailureText, run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", run.Text, StringComparison.Ordinal);
    }

    // ---- SQL ----

    private protected async Task<List<string>> TextsAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) result.Add(reader.GetString(0));
        return result;
    }

    private protected async Task ExecuteAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>断られるはずの文を流し、DB が返した SQLSTATE を返す。</summary>
    private protected static async Task<string> RefusedSqlStateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct))).SqlState;
    }

    // ---- 診療の場面（見本のマスタで） ----

    /// <summary>見本のマスタで処方を1件確定する（<paramref name="drugCode"/> を1日1回 朝食後）。(処方ID, 版ID) を返す。</summary>
    private protected async Task<(string Id, string VersionId)> PrescribeAsync(Setup s, string patientId, string encounterId, string drugVersion = FirstVersion, string usageVersion = FirstVersion, string drugCode = "KX0002")
    {
        var m = new MasterIds(await ReleaseIdAsync(s.Tenant, "drug", drugVersion), await ReleaseIdAsync(s.Tenant, "usage", usageVersion));
        var (rx, revision) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, Line(m, 1, drugCode, Uniform("1"), "KU0101", "28"));
        return (rx, await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, revision));
    }

    /// <summary>見本のマスタで検査の指示を1件確定する。</summary>
    private protected async Task<(string Id, string VersionId)> OrderLabAsync(Setup s, string patientId, string encounterId, string version = FirstVersion, string testCode = "ZL5001")
    {
        var m = new LabMaster(await ReleaseIdAsync(s.Tenant, "lab", version));
        var (id, revision) = await CreateLabOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveLabOkAsync(s.Physician, id, LabSaveBody(patientId, encounterId, revision, "next_visit", "outside", null, LabItem(m, 1, testCode)));
        return (id, await FinalizeLabOkAsync(s.Physician, id, patientId, encounterId, revision));
    }

    private protected async Task<HttpResponseMessage> AddDiseaseAsync(Setup s, string patientId, string encounterId, string version = FirstVersion, string code = "KD0001")
    {
        var release = (await ReleaseIdAsync(s.Tenant, "disease", version)).ToString();
        return await s.Physician.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["disease"] = new JsonObject
            {
                ["name"] = new JsonObject { ["coded"] = true, ["releaseId"] = release, ["code"] = code },
                ["modifiers"] = new JsonArray(new JsonObject { ["releaseId"] = release, ["code"] = "KM0001" }),
                ["startedOn"] = "2025-04-01", ["suspected"] = false, ["primary"] = false, ["outcome"] = new JsonObject { ["kind"] = "none" },
            },
        });
    }

    /// <summary>見本のマスタで病名を1件確定する。版ID を返す。</summary>
    private protected async Task<string> AddDiseaseOkAsync(Setup s, string patientId, string encounterId, string version = FirstVersion, string code = "KD0001")
    {
        var response = await AddDiseaseAsync(s, patientId, encounterId, version, code);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"病名：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return (string)(await JsonOf(response))!["versionId"]!;
    }

    /// <summary>確定した処方・検査の指示・病名の、確定の中身と、それが指すマスタの行の値（患者をまたがない、医療機関の全部）。切り替えの前後で変わらないこと（HZ-116・HZ-126）を見る。</summary>
    private protected Task<List<string>> FinalizedWithMasterRowsAsync(TestTenant tenant) => TextsAsync("""
        SELECT x FROM (
          SELECT 'rx|' || to_jsonb(v)::text || to_jsonb(l)::text || to_jsonb(d)::text || to_jsonb(u)::text AS x
            FROM orders.prescription_version v JOIN orders.prescription_line l ON l.tenant_id = v.tenant_id AND l.content_id = v.content_id
            JOIN orders.drug d ON d.tenant_id = l.tenant_id AND d.release_id = l.drug_release_id AND d.code = l.drug_code
            JOIN orders.usage u ON u.tenant_id = l.tenant_id AND u.release_id = l.usage_release_id AND u.code = l.usage_code WHERE v.tenant_id = @t
          UNION ALL SELECT 'lab|' || to_jsonb(v)::text || to_jsonb(i)::text || to_jsonb(t)::text
            FROM orders.lab_order_version v JOIN orders.lab_order_item i ON i.tenant_id = v.tenant_id AND i.content_id = v.content_id
            JOIN orders.lab_test t ON t.tenant_id = i.tenant_id AND t.release_id = i.test_release_id AND t.code = i.test_code WHERE v.tenant_id = @t
          UNION ALL SELECT 'disease|' || to_jsonb(v)::text || to_jsonb(c)::text || to_jsonb(m)::text
            FROM orders.disease_version v JOIN orders.disease_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            JOIN orders.disease_master m ON m.tenant_id = c.tenant_id AND m.release_id = c.disease_release_id AND m.code = c.disease_code WHERE v.tenant_id = @t) rows
        ORDER BY 1
        """, ("t", tenant.Id));
}
