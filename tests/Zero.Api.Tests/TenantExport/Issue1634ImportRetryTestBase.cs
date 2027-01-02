using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Portability;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 取り込みが途中で失敗しても、同じ DB でやり直せる（#1634、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト）。
/// 根拠：チケット #1634 の受入条件、docs/specs/tenant-import-retry.md（4節の流れ、6節の tenancy.import_event と所属、7節の時計の幅、8節の失敗、9.2節の IR-1〜IR-13）、ADR-0069。
/// 比べ方：表の名前を書き並べず、DB の目録から読んだ全部の表の全行を、取り込みの前後で比べる（除くのは tenancy.import_event だけ）。表が増えても自動で対象になる（9.2節）。
/// 失敗の起こし方：製品のコードに口を足さず、取り込み先の DB に、追加を拒むトリガーを試験が付ける。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。合わせ込みはこのファイルの中で済む）：
/// <list type="bullet">
/// <item>IX1 登録を足せる internal の引数（5節・9.2節）の型は <c>Action&lt;IServiceCollection&gt;</c> で、<c>TenantPortabilityCommands.ImportAsync</c> にあり、組み立ての登録がすべて済んだ後に呼ばれる。
///    引数の名前と順は決めず、<see cref="ImportWithAsync"/> が型で探す。</item>
/// <item>IX2 トリガーの例外のように、DB が拒んだときの import_event の rule は、<c>db.</c> と小文字の SQLSTATE（6.1節）。マスタの読み込み（T3）は <c>orders.master_load_failed</c>（8節）。</item>
/// <item>IX3 一意の制約や待ちの時間切れで T2 で止まったときの rule は、出力と同じ符号（tenant.already_exists・tenant.import_in_progress）。</item>
/// </list>
/// 架空のデータだけを使う。
/// </summary>
public abstract class Issue1634ImportRetryTestBase : TenantExportTestBase
{
    protected const string RolledBack = "取り消しました。取り込みの記録のほかは何も残っていません";
    protected const string AlreadyExists = "tenant.already_exists";
    protected const string AlreadyImported = "この書き出しは取り込み済みです";
    protected const string AnotherExportIsIn = "別の書き出しが入っています。この書き出しは入っていません";
    protected const string SameIdDifferentContent = "書き出しIDは同じですが、ファイルの中身が違います";
    protected const string RunTheSameCommandAgain = "同じコマンドをもう一度流してください";
    protected const string WidenGuidance = "幅を広げて取り込めます";

    /// <summary>失敗を起こすトリガーの SQLSTATE と、例外の本文の目印（出力・記録に出てはならない。6.1節・8節）。</summary>
    protected const string FailureRule = "db.zt634";

    protected const string FailureText = "架空の例外の本文ZQ1634";

    private const string FailureFunction = "issue1634_fail";

    /// <summary>試験の書き出しの日時の形。</summary>
    private const string Ts = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";

    protected static DateTime Parse(JsonNode? value) =>
        DateTime.ParseExact((string)value!, Ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    protected static string Format(DateTime value) => value.ToString(Ts, CultureInfo.InvariantCulture);

    /// <summary>1マイクロ秒（DB の timestamptz と書き出しの刻み）。</summary>
    protected static readonly TimeSpan Microsecond = TimeSpan.FromTicks(10);

    // ---- 全部の表の比べ（9.2節） ----

    /// <summary>医療機関のデータも台帳も移行の記録も含む、全部のスキーマの全部の表の全行。除くのは tenancy.import_event だけ。</summary>
    protected internal static async Task<SortedDictionary<string, List<string>>> WholeDatabaseAsync(TestDatabase db)
    {
        await using var connection = await OpenAsync(db);
        var tables = new List<string>();
        await using (var command = new NpgsqlCommand("""
            SELECT format('%I.%I', n.nspname, c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p') AND n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
              AND NOT (n.nspname = 'tenancy' AND c.relname = 'import_event')
            ORDER BY 1
            """, connection))
        await using (var reader = await command.ExecuteReaderAsync(Ct))
            while (await reader.ReadAsync(Ct)) tables.Add(reader.GetString(0));

        Assert.True(tables.Count > 100, $"DB の目録から読めた表が {tables.Count} しかない（比べが空振りする）");
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
#pragma warning disable CA2100 // 表の名前は、試験用の DB の目録から読んで format('%I') で引用したものだけ
            await using var command = new NpgsqlCommand($"SELECT row_to_json(t)::text FROM {table} t", connection);
#pragma warning restore CA2100
            var rows = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
            rows.Sort(StringComparer.Ordinal);
            result[table] = rows;
        }

        return result;
    }

    /// <summary>何も変わっていない。失敗の文には表の名前と行の数だけを出す。</summary>
    protected internal static void AssertNothingChanged(SortedDictionary<string, List<string>> before, SortedDictionary<string, List<string>> after, string because)
    {
        Assert.Equal(before.Keys, after.Keys);
        var changed = before.Where(t => !t.Value.SequenceEqual(after[t.Key], StringComparer.Ordinal)).Select(t => $"{t.Key}（{t.Value.Count} 行 → {after[t.Key].Count} 行）").ToList();
        Assert.True(changed.Count == 0, $"{because}：取り込みの前と違う表がある：{string.Join("、", changed)}");
    }

    /// <summary>成功の後：前からあった行は1行も変わらず、増えた行は取り込んだ医療機関のものだけ。</summary>
    protected static void AssertOnlyRowsOfTenantWereAdded(SortedDictionary<string, List<string>> before, SortedDictionary<string, List<string>> after, Guid tenant)
    {
        foreach (var (table, rows) in before)
        {
            var left = after[table].GroupBy(r => r, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            foreach (var row in rows)
            {
                Assert.True(left.GetValueOrDefault(row) > 0, $"前からあった行が {table} で変わった・消えた");
                left[row]--;
            }

            var key = table == "tenancy.tenant" ? "id" : "tenant_id";
            foreach (var added in left.Where(r => r.Value > 0))
                Assert.True((string?)JsonNode.Parse(added.Key)![key] == tenant.ToString("D"), $"{table} に、取り込んだ医療機関のものでない行が増えた");
        }
    }

    // ---- 取り込みの記録（6.1節） ----

    protected sealed record ImportEvent(Guid ImportId, string Event, Guid ExportId, string ManifestSha256, Guid Target, int ToleranceMinutes, string? Rule);

    protected static async Task<List<ImportEvent>> EventsAsync(TestDatabase db)
    {
        await using var connection = await OpenAsync(db);
        await using var command = new NpgsqlCommand(
            "SELECT import_id, event, export_id, manifest_sha256, target_tenant_id, clock_tolerance_minutes, rule FROM tenancy.import_event ORDER BY occurred_at, event DESC", connection);
        var list = new List<ImportEvent>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
            list.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetGuid(4), reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        return list;
    }

    protected static Guid ExportIdOf(string folder) => Guid.Parse((string)ManifestOf(folder)["exportId"]!);

    /// <summary>1回の取り込みの記録が、始まりと終わりの2行だけで、どの書き出しを・どの医療機関へ・どの幅で取り込んだかを持つ。</summary>
    protected static void AssertOneImport(IReadOnlyList<ImportEvent> events, string folder, Guid tenant, string end, string? rule = null, int tolerance = 10)
    {
        Assert.Equal(["started", end], events.Select(e => e.Event));
        Assert.Single(events.Select(e => e.ImportId).Distinct());
        var sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, "manifest.json"))));
        Assert.All(events, e =>
        {
            Assert.Equal(ExportIdOf(folder), e.ExportId);
            Assert.Equal(sha, e.ManifestSha256);
            Assert.Equal(tenant, e.Target);
            Assert.Equal(tolerance, e.ToleranceMinutes);
        });
        Assert.Null(events[0].Rule);
        if (end == "failed" && rule is null) Assert.NotNull(events[1].Rule);
        else Assert.Equal(rule, events[1].Rule);
    }

    // ---- 失敗の起こし方 ----

    /// <summary>取り込み先の表に、追加（<paramref name="on"/> で UPDATE も選べる）を拒むトリガーを付ける。<paramref name="when"/> は plpgsql の条件。</summary>
    protected static async Task AddFailureAsync(TestDatabase db, string table, string on = "INSERT", string when = "true", bool deferred = false) =>
        await ExecAsync(db, $"""
            CREATE FUNCTION public.{FailureFunction}() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN
              IF {when} THEN RAISE EXCEPTION USING ERRCODE = 'ZT634', MESSAGE = '{FailureText}'; END IF;
              RETURN NEW;
            END $f$;
            {(deferred
                ? $"CREATE CONSTRAINT TRIGGER {FailureFunction} AFTER {on} ON {table} DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.{FailureFunction}()"
                : $"CREATE TRIGGER {FailureFunction} BEFORE {on} ON {table} FOR EACH ROW EXECUTE FUNCTION public.{FailureFunction}()")};
            """);

    protected static async Task RemoveFailureAsync(TestDatabase db) => await ExecAsync(db, $"DROP FUNCTION public.{FailureFunction}() CASCADE");

    // ---- 取り込みの組み立てへの差し込み（IX1） ----

    /// <summary>取り込みを、登録を足して呼ぶ（試験だけが使う internal の引数。IR-3・IR-9・IR-10）。</summary>
    protected static async Task<(int Exit, string Output)> ImportWithAsync(TargetSite target, string folder, Action<IServiceCollection> configure)
    {
        var method = typeof(OperatorCommands).Assembly.GetType("Zero.Api.TenantPortabilityCommands", throwOnError: true)!
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .SingleOrDefault(m => m.Name == "ImportAsync" && m.GetParameters().Any(p => p.ParameterType == typeof(Action<IServiceCollection>)))
            ?? throw new Xunit.Sdk.XunitException("TenantPortabilityCommands.ImportAsync に、登録を足せる引数（Action<IServiceCollection>）がない（tenant-import-retry.md 5節・9.2節）");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Zero"] = target.Database.ConnectionString,
            ["ConnectionStrings:ZeroMigration"] = target.Database.OwnerConnectionString,
        }).Build();
        var output = new StringWriter();
        var arguments = method.GetParameters().Select(p => p.ParameterType switch
        {
            var t when t == typeof(Action<IServiceCollection>) => configure,
            var t when typeof(IConfiguration).IsAssignableFrom(t) => configuration,
            var t when t == typeof(string) => folder,
            var t when t == typeof(TextWriter) => output,
            var t when t == typeof(CancellationToken) => Ct,
            _ when p.HasDefaultValue => p.DefaultValue,
            var t when t == typeof(int) => 10,
            var t when t == typeof(TimeSpan) => (object)TimeSpan.FromMinutes(10),
            var t => throw new Xunit.Sdk.XunitException($"ImportAsync の引数 {p.Name}（{t.Name}）に渡す値が分からない（試験の合わせ込みが要る）"),
        }).ToArray();
        var exit = await (Task<int>)method.Invoke(null, arguments)!;
        return (exit, output.ToString());
    }

    /// <summary>部分 <paramref name="section"/> の ImportAsync（T5）の直前に、取り込みの作業の単位の中で <paramref name="act"/> を行う。</summary>
    protected static Action<IServiceCollection> Before(string section, Func<IServiceProvider, CancellationToken, Task> act) => services =>
    {
        var sections = services.Where(d => d.ServiceType == typeof(ITenantPortableSection)).ToList();
        Assert.NotEmpty(sections);
        foreach (var d in sections)
        {
            services.Remove(d);
            services.Add(new ServiceDescriptor(typeof(ITenantPortableSection), sp => new SectionProbe(
                (ITenantPortableSection)(d.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, d.ImplementationType!)), section, ct => act(sp, ct)), d.Lifetime));
        }
    };

    private sealed class SectionProbe(ITenantPortableSection inner, string section, Func<CancellationToken, Task> act) : ITenantPortableSection
    {
        public string Section => inner.Section;

        public IReadOnlyList<PortableItemType> ItemTypes => inner.ItemTypes;

        public IReadOnlyList<PortableNotice> Notices => inner.Notices;

        public Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken) => inner.ExportAsync(writer, cancellationToken);

        public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken) => inner.ValidateAsync(reader, cancellationToken);

        public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
        {
            if (Section == section) await act(cancellationToken);
            await inner.ImportAsync(reader, cancellationToken);
        }
    }

    // ---- 場面 ----

    /// <summary>
    /// 7.3節の場面に、文書（渡し方）と診療支援層（設定の変更）の行を足す。全部の部分（T5）に入る行があるようにするため（段ごとの失敗を、どの部分でも起こす）。
    /// </summary>
    protected async Task<Scenario> SeedEverySectionAsync(string code, string name, string marker, int slot)
    {
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var method = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["label"] = "架空の渡し方", ["displayOrder"] = 1 };
        using (var created = await s.Admin1.PostAsync("/api/document-handover-methods", method))
            Assert.True(created.IsSuccessStatusCode, $"文書の渡し方：{(int)created.StatusCode} {await created.Content.ReadAsStringAsync(Ct)}");
        await ExecAsync(Root.Database, """
            WITH u AS (SELECT tenant_id, user_id FROM access.staff WHERE id = @s),
            c AS (INSERT INTO care.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by, changed_at)
                  SELECT gen_random_uuid(), tenant_id, 'care.extraction.since_last_visit_days', 1, NULL, '{"days": 42}', '最初の設定（架空）', user_id, now() FROM u)
            INSERT INTO care.setting (tenant_id, key, value, revision, updated_at, updated_by) SELECT tenant_id, 'care.extraction.since_last_visit_days', '{"days": 42}', 1, now(), user_id FROM u
            """, ("s", s.AdminStaff1.StaffId));
        return s;
    }

    /// <summary>取り込み先に、ほかの医療機関 C が先に入って使える状態の DB を作る。</summary>
    protected async Task<(TargetSite Target, Scenario C, string FolderC)> NewTargetUsedByAnotherClinicAsync()
    {
        var c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        var folder = await ExportOkAsync(c.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        return (target, c, folder);
    }

    protected static async Task<string?> StatusAsync(TestDatabase db, Guid tenant) =>
        (await TextsAsync(db, "SELECT status FROM tenancy.tenant WHERE id = @t", ("t", tenant))).SingleOrDefault();

    /// <summary>取り込んだ医療機関が、元と同じ中身で1回分だけ入り、使える状態になっている（往復の比較。tenant-export.md 7節）。</summary>
    protected async Task AssertImportedAsync(TargetSite target, Guid tenant, string because = "")
    {
        AssertSnapshotsEqual(await SnapshotAsync(Root.Database, tenant), await SnapshotAsync(target.Database, tenant), because);
        Assert.Equal("active", await StatusAsync(target.Database, tenant));
    }

    /// <summary>細工：受付の担当医を、医師の職種を持たない事務の職員にする（T5 の途中で role.not_held_at_time で拒まれる）。</summary>
    protected static void TamperAttendingPhysician(string folder, Scenario s) =>
        Rewrite(folder, "reception/encounter.ndjson", rows =>
        {
            rows[0]["attendingPhysician"] = s.Setup.ClerkStaffId.ToString();
            return rows;
        });

    // ---- 職種の履歴の細工（時計のずれ・直前直後の変更を、書き出しの日時で作る） ----

    /// <summary>
    /// 職員の職種の履歴を、いまの職種につながるように足す。<paramref name="steps"/> は（変更の日時, 変更の前の職種）を古い順に並べたもの。最後の変更の後が、いまの職種になる。
    /// </summary>
    protected internal static void AddRoleHistory(string folder, Guid staff, Guid changedByStaff, params (DateTime At, string[] Before)[] steps)
    {
        var people = RowsOf(folder, "access/staff.ndjson");
        var now = people.Single(r => (string)r["id"]! == staff.ToString())["roles"]!.AsArray().Select(r => (string)r!).ToArray();
        var changedBy = (string)people.Single(r => (string)r["id"]! == changedByStaff.ToString())["userId"]!;
        static JsonArray Roles(string[] roles) => new([.. roles.Order(StringComparer.Ordinal).Select(r => (JsonNode?)JsonValue.Create(r))]);
        Rewrite(folder, "access/staff_role_change.ndjson", rows =>
        {
            Assert.DoesNotContain(rows, r => (string)r["staffId"]! == staff.ToString()); // もとの履歴と混ざらない職員だけに使う
            var id = 900000 + rows.Count;
            for (var i = 0; i < steps.Length; i++)
            {
                rows.Add(new JsonObject
                {
                    ["id"] = id + i, ["staffId"] = staff.ToString(), ["changedBy"] = changedBy, ["changedAt"] = Format(steps[i].At),
                    ["rolesBefore"] = Roles(steps[i].Before), ["rolesAfter"] = Roles(i + 1 < steps.Length ? steps[i + 1].Before : now), ["reason"] = "試験の職種の変更",
                    ["changeRequestId"] = null, ["approvedBy"] = null, ["approvalKind"] = "before_approval",
                });
            }

            return rows;
        });
        Rewrite(folder, "access/staff.ndjson", rows =>
        {
            var row = rows.Single(r => (string)r["id"]! == staff.ToString());
            row["rolesRevision"] = (int)row["rolesRevision"]! + steps.Length;
            return rows;
        });
    }

    /// <summary>いまの職種を書き換える（<see cref="AddRoleHistory"/> の前に使う）。</summary>
    protected static void SetCurrentRoles(string folder, Guid staff, params string[] roles) =>
        Rewrite(folder, "access/staff.ndjson", rows =>
        {
            rows.Single(r => (string)r["id"]! == staff.ToString())["roles"] = new JsonArray([.. roles.Order(StringComparer.Ordinal).Select(r => (JsonNode?)JsonValue.Create(r))]);
            return rows;
        });

    /// <summary>幅を指定して取り込む（7.3節）。</summary>
    protected static Task<(int Exit, string Output)> ImportWithToleranceAsync(TargetSite target, string folder, string minutes) =>
        RunWithSettingsAsync(target.Database, target.Settings, "", "--import-tenant", folder, "--clock-tolerance-minutes", minutes);

    /// <summary>監査の連鎖の行（番号の順。番号・操作・操作した者の種類・対象）。</summary>
    protected static Task<List<string>> AuditEntriesAsync(TestDatabase db, Guid tenant) =>
        TextsAsync(db, "SELECT chain_seq || '|' || action || '|' || actor_kind || '|' || target_id FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' ORDER BY chain_seq", ("t", tenant));

    /// <summary>出力と取り込みの記録に、患者・職員・医療機関の名前、例外の本文が出ない（3.1節・6.1節・8節）。</summary>
    protected static async Task AssertNoContentLeaksAsync(TargetSite target, Scenario s, string output)
    {
        var records = string.Concat(await TextsAsync(target.Database, "SELECT row_to_json(e)::text FROM tenancy.import_event e"));
        foreach (var secret in new[] { "架空　太", FailureText, "架空 事務", "試験 管理者", "架空第一クリニック", s.PatientIds[0], s.PatientIds[1] })
        {
            Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, records, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(s.Tenant.Code, records, StringComparison.Ordinal);
    }

    protected static ServiceDescriptor Committer(Func<NpgsqlTransaction, Func<Task>, Task> commit) =>
        ServiceDescriptor.Singleton<Zero.Kernel.Data.TransactionCommitter>(_ => new ReplacedCommitter(commit));

    private sealed class ReplacedCommitter(Func<NpgsqlTransaction, Func<Task>, Task> commit) : Zero.Kernel.Data.TransactionCommitter
    {
        public override Task CommitAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken) => commit(transaction, () => base.CommitAsync(transaction, cancellationToken));
    }
}
