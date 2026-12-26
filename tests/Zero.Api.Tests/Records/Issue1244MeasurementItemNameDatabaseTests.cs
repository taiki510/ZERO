using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Platform;
using Zero.Modules.Reception;
using Zero.Modules.Records;
using Zero.Modules.Tenancy;
using static Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 測定の項目の名前を DB が書き換えさせない（#1244、リスクA。docs/specs/preinterview.md 17.2・17.6 の PI-22）の受入試験。実装より先に qa が書いた。
/// トリガーで断ることを、権限で先に止まらない操作（zero_app は UPDATE の権限を持つ。所有者は全部を持つ）で、SQLSTATE（ZR001）まで照らす。
/// 移行の試験は、名前を変えたことのある項目と予診の入った、移行の前の版の DB に当てる（Issue658AddendumMigrationTests と同じ形）。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1244")]
public sealed class Issue1244MeasurementItemNameDatabaseTests : RecordsTestBase
{
    /// <summary>#1244 の移行の1つ前の版。</summary>
    private const string BeforeImmutableName = "20261222052731_RecordQuotations";

    /// <summary>#1244 の移行。名前は実装の PR で決まる（null は最新まで）。決まったらここに書き、後から足される移行が混ざらないようにする。</summary>
    private const string? ImmutableName = "20261226195315_MeasurementItemNameImmutable";

    /// <summary>1つの文を、その医療機関のトランザクションで流して戻す。断られた SQLSTATE と文を返す（通れば null）。1行も当たらなければ落とす。</summary>
    private static async Task<(string? State, string Message)> TryAsync(string connectionString, Guid tenant, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
        try
        {
            Assert.True(await IsolationDb.ExecAsync(connection, sql, transaction, parameters) == 1, $"1行に当たるはずの文が当たっていない：{sql}");
            return (null, "");
        }
        catch (PostgresException ex)
        {
            return (ex.SqlState, ex.MessageText);
        }
        finally
        {
            await transaction.RollbackAsync(Ct);
        }
    }

    // ---------- PI-22：名前の UPDATE を拒む（#1244 の受入条件1・3） ----------

    [Theory]
    [Trait("Req", "PI-22")]
    [Trait("Hazard", "HZ-188")]
    [InlineData("zero_app")]
    [InlineData("所有者")]
    public async Task PI22_the_database_refuses_any_update_of_the_name_with_ZR001_and_still_allows_range_order_and_active(string role)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空の医療機関");
        var (admin, _) = await LoginStaffAsync(tenant, "test-user-91", "架空 管理一", Role.Admin);
        var standard = Guid.Parse((await AddStandardAsync(admin))["body_weight"]);
        var own = Guid.Parse(await AddItemAsync(admin, "腹囲"));
        var unused = Guid.Parse(await AddItemAsync(admin, "足囲"));
        await SetActiveAsync(admin, unused.ToString(), false);
        var connection = role == "zero_app" ? Root.Database.ConnectionString : Root.Database.OwnerConnectionString;
        Task<(string? State, string Message)> Try(Guid item, string set, params (string, object)[] more) =>
            TryAsync(connection, tenant.Id, $"UPDATE records.measurement_item SET {set} WHERE id = @i", [("i", item), .. more]);
        var before = await ItemsPrintAsync(Root.Database, tenant.Id);

        foreach (var (what, item, stored) in new[] { ("標準の項目", standard, "体重"), ("医療機関の項目", own, "腹囲"), ("使わない項目", unused, "足囲") })
        {
            foreach (var name in new[] { "別の名前", stored + " ", " " + stored, stored + Invisible, stored + "（立位）" })
            {
                var refused = await Try(item, "name = @n", ("n", name));
                Assert.True(refused.State == "ZR001", $"{what}の名前を「{name}」にする：ZR001 のはずが {refused.State ?? "通った"}");
                Assert.Contains("名前", refused.Message, StringComparison.Ordinal);
            }

            // 正しい変更（範囲・revision）と一緒でも拒む
            Assert.Equal("ZR001", (await Try(item, "name = @n, range_low = 20, range_high = 200, revision = revision + 1", ("n", "別の名前"))).State);

            // 断りすぎない：範囲・並び順・使う／使わないと、同じ名前を書く UPDATE（EF が全列を書くとき）は通る
            Assert.Null((await Try(item, "range_low = 20, range_high = 200, revision = revision + 1")).State);
            Assert.Null((await Try(item, "display_order = 3, active = NOT active, revision = revision + 1")).State);
            Assert.Null((await Try(item, "name = @n, display_order = 3", ("n", stored))).State);
        }

        // INSERT … ON CONFLICT DO UPDATE の道でも拒む
        Assert.Equal("ZR001", (await TryAsync(connection, tenant.Id, """
            INSERT INTO records.measurement_item (id, tenant_id, code, name, unit, decimal_places, display_order)
            SELECT id, tenant_id, code, '別の名前', unit, decimal_places, display_order FROM records.measurement_item WHERE id = @i
            ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name
            """, ("i", own))).State);

        // 関数を置き換えても、前からの守り（符号・標準の種類・単位・小数の桁・ID・医療機関）が残る
        foreach (var set in new[]
                 {
                     "code = 'other_code'", "standard_kind = NULL", "unit = 'cm'", "decimal_places = 2", "id = gen_random_uuid()", "tenant_id = gen_random_uuid()",
                 })
            Assert.True((await Try(standard, set)).State == "ZR001", $"{set} が ZR001 で断られない");
        Assert.Equal("ZR001", (await Try(own, "standard_kind = 'body_height'")).State);

        Assert.Equal(before, await ItemsPrintAsync(Root.Database, tenant.Id));
    }

    // ---------- PI-22：行の入った DB への移行（受入条件3） ----------

    /// <summary>移行で変わってはならない表（全列を比べる）と、場面に入れる行の数。</summary>
    private static readonly (string Table, long Rows)[] Tables =
    [
        ("measurement_item", 6), ("measurement_item_change", 8), ("preinterview", 2), ("preinterview_version", 3), ("preinterview_measurement", 7), ("preinterview_voiding", 1),
    ];

    /// <summary>#1244 の前の正しい操作でできた項目。標準と違う名前・前後の空白・見えない文字・同じ名前の2つ・使わない項目のどれでも移行が落ちない（一意の索引・CHECK を足していない）。</summary>
    private static readonly (string Key, string? Kind, string Unit, string Name, bool Active, int Revision)[] Items =
    [
        ("weight", "body_weight", "kg", "着衣の体重", true, 2), ("spaced", null, "cm", " 腹囲　", true, 2), ("invisible", null, "cm", $"腹{Invisible}囲", true, 1),
        ("same1", null, "cm", "腹囲", true, 1), ("same2", null, "cm", "腹囲", true, 1), ("unused", null, "kg", "体重", false, 1),
    ];

    [Fact]
    [Trait("Req", "PI-22")]
    [Trait("Hazard", "HZ-188")]
    public async Task PI22_the_migration_leaves_renamed_items_and_preinterviews_unchanged_and_refuses_renames_afterwards()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await AuditModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        await AccessModule.MigrateAsync(owner, Ct);
        await PatientsModule.MigrateAsync(owner, Ct);
        await ReceptionModule.MigrateAsync(owner, Ct);
        await MigrateRecordsToAsync(owner, BeforeImmutableName);
        var tenant = (await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct)).Value;
        var ids = Items.ToDictionary(i => i.Key, _ => Guid.NewGuid(), StringComparer.Ordinal);
        await InsertAsync(owner, tenant, ids);
        // 対照：移行の前は、名前の UPDATE が通る（移行で断るようになったことを確かめている）
        Assert.Null((await TryAsync(owner, tenant, Rename, ("i", ids["weight"]), ("n", "体重"))).State);
        var before = await DumpAsync(owner, tenant);
        Assert.All(Tables, t => Assert.True(before[t.Table].Rows == t.Rows, $"場面の {t.Table} の行が {before[t.Table].Rows} 件（{t.Rows} 件のはず）"));

        await MigrateRecordsToAsync(owner, ImmutableName);

        var after = await DumpAsync(owner, tenant);
        Assert.All(Tables, t => Assert.Equal(before[t.Table], after[t.Table]));
        foreach (var (key, _, _, stored, _, _) in Items)
        {
            foreach (var (role, connection) in new[] { ("zero_app", database.ConnectionString), ("所有者", owner) })
            {
                var refused = await TryAsync(connection, tenant, Rename, ("i", ids[key]), ("n", "体重（着衣）"));
                Assert.True(refused.State == "ZR001", $"{role} が「{stored}」の名前を変える：ZR001 のはずが {refused.State ?? "通った"}");
                Assert.Null((await TryAsync(connection, tenant, "UPDATE records.measurement_item SET range_low = 1, range_high = 300, revision = revision + 1 WHERE id = @i", ("i", ids[key]))).State);
            }
        }

        // 標準の名前・きれいな名前へ戻す UPDATE も拒む（過去の予診の名前が変わる）
        Assert.Equal("ZR001", (await TryAsync(owner, tenant, Rename, ("i", ids["weight"]), ("n", "体重"))).State);
        Assert.Equal("ZR001", (await TryAsync(owner, tenant, Rename, ("i", ids["spaced"]), ("n", "腹囲"))).State);
        Assert.Equal("6", await TextAsync(database,
            "SELECT count(*) FROM pg_class WHERE relnamespace = 'records'::regnamespace AND relname = ANY(@n) AND relrowsecurity AND relforcerowsecurity", ("n", Tables.Select(t => t.Table).ToArray())));

        // 1つ前の版に戻す（Down）と、元の関数に戻る：名前は変えられ、単位の守りは残り、行は変わらない
        await MigrateRecordsToAsync(owner, BeforeImmutableName);
        Assert.Null((await TryAsync(owner, tenant, Rename, ("i", ids["weight"]), ("n", "体重"))).State);
        Assert.Equal("ZR001", (await TryAsync(owner, tenant, "UPDATE records.measurement_item SET unit = 'cm' WHERE id = @i", ("i", ids["weight"]))).State);
        var reverted = await DumpAsync(owner, tenant);
        Assert.All(Tables, t => Assert.Equal(before[t.Table], reverted[t.Table]));
    }

    private const string Rename = "UPDATE records.measurement_item SET name = @n WHERE id = @i";

    private static async Task MigrateRecordsToAsync(string owner, string? migration)
    {
        var options = new DbContextOptionsBuilder<RecordsDbContext>();
        RecordsDbContext.Configure(options, owner);
        await using var db = new RecordsDbContext(options.Options);
        await db.GetService<IMigrator>().MigrateAsync(migration, cancellationToken: Ct);
    }

    /// <summary>項目（名前を変えたものは履歴が2行）と、予診2件（1件目は2版、2件目は取消）を入れる。</summary>
    private static async Task InsertAsync(string owner, Guid tenant, Dictionary<string, Guid> ids)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
        var staff = Guid.NewGuid();
        foreach (var (key, kind, unit, name, active, revision) in Items)
        {
            await IsolationDb.ExecAsync(connection, """
                INSERT INTO records.measurement_item (id, tenant_id, code, standard_kind, name, unit, decimal_places, display_order, active, revision)
                VALUES (@i, @t, @code, nullif(@k, ''), @n, @u, 1, 10, @a, @r)
                """, transaction, ("i", ids[key]), ("t", tenant), ("code", kind ?? $"kakuu_{key}"), ("k", kind ?? ""), ("n", name), ("u", unit), ("a", active), ("r", revision));
            for (var r = 1; r <= revision; r++)
                await IsolationDb.ExecAsync(connection, """
                    INSERT INTO records.measurement_item_change (id, tenant_id, item_id, kind, name, display_order, active, revision, changed_by)
                    VALUES (gen_random_uuid(), @t, @i, @k, @n, 10, @a, @r, @s)
                    """, transaction, ("t", tenant), ("i", ids[key]), ("k", r == 1 ? "created" : "updated"), ("n", r == revision ? name : name.Trim() + "の前の名前"), ("a", active), ("r", r), ("s", staff));
        }

        foreach (var (versions, keys) in new[] { (2, new[] { "weight", "spaced", "invisible" }), (1, ["same1"]) })
        {
            var (patient, encounter, preinterview) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            await IsolationDb.ExecAsync(connection, """
                INSERT INTO records.preinterview (id, tenant_id, patient_id, encounter_id, created_by, create_request_id) VALUES (@p, @t, @q, @e, @s, gen_random_uuid())
                """, transaction, ("p", preinterview), ("t", tenant), ("q", patient), ("e", encounter), ("s", staff));
            for (var v = 1; v <= versions; v++)
            {
                var version = Guid.NewGuid();
                await IsolationDb.ExecAsync(connection, """
                    INSERT INTO records.preinterview_version (id, tenant_id, preinterview_id, patient_id, encounter_id, version_number, previous_version_number, measured_at,
                        correction_reason, recorded_by, recorded_profession, request_id)
                    VALUES (@v, @t, @p, @q, @e, @n, nullif(@n - 1, 0), now() - interval '1 day', nullif(@c, ''), @s, 'nurse', gen_random_uuid())
                    """, transaction, ("v", version), ("t", tenant), ("p", preinterview), ("q", patient), ("e", encounter), ("n", v), ("c", v == 1 ? "" : "架空の理由：測り直した"), ("s", staff));
                foreach (var key in keys)
                    await IsolationDb.ExecAsync(connection, """
                        INSERT INTO records.preinterview_measurement (id, tenant_id, version_id, patient_id, item_id, unit, decimal_places, value, out_of_range_confirmed)
                        SELECT gen_random_uuid(), @t, @v, @q, id, unit, decimal_places, @x, false FROM records.measurement_item WHERE id = @i
                        """, transaction, ("t", tenant), ("v", version), ("q", patient), ("i", ids[key]), ("x", 80.5m + v));
            }

            if (versions == 1)
                await IsolationDb.ExecAsync(connection, """
                    INSERT INTO records.preinterview_voiding (id, tenant_id, preinterview_id, patient_id, encounter_id, reason, voided_by, request_id)
                    VALUES (gen_random_uuid(), @t, @p, @q, @e, '架空の理由：受付を誤った', @s, gen_random_uuid())
                    """, transaction, ("t", tenant), ("p", preinterview), ("q", patient), ("e", encounter), ("s", staff));
        }

        await transaction.CommitAsync(Ct);
    }

    /// <summary>表ごとの行の数と、全部の行の全部の列。</summary>
    private static async Task<Dictionary<string, (long Rows, string Values)>> DumpAsync(string owner, Guid tenant)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var transaction = await IsolationDb.BeginForAsync(connection, tenant.ToString());
        var dump = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
        foreach (var (table, _) in Tables)
        {
            var rows = (long)(await IsolationDb.ScalarAsync(connection, $"SELECT count(*) FROM records.{table}", transaction))!;
            dump[table] = (rows, (string)(await IsolationDb.ScalarAsync(connection, $"SELECT coalesce(string_agg(to_jsonb(t)::text, E'\\n' ORDER BY t.id), '') FROM records.{table} t", transaction))!);
        }

        return dump;
    }
}
